using System.Text;
using JobRadar.Data;
using JobRadar.Extraction;
using JobRadar.Rating;
using JobRadar.Sources;
using JobRadar.Sources.Http;

namespace JobRadar.App;

/// <summary>What changed. NewCurated has the Curated postings a fetch brought in, new or reposted; it's empty for anything else.</summary>
public sealed class PostingsChangedEventArgs(IReadOnlyList<long> newCurated) : EventArgs
{
    /// <summary>A change that brought in no new Curated posting, such as a rescore.</summary>
    public static readonly PostingsChangedEventArgs NothingNew = new([]);

    public IReadOnlyList<long> NewCurated => newCurated;
}

/// <summary>
/// The app's data, scoring and fetching services, started off the UI thread and shut down in order. It holds no UI
/// types: <see cref="PostingsChanged"/> is raised on the thread pool, and the UI marshals it.
/// </summary>
public sealed class AppHost : IAsyncDisposable
{
    /// <summary>How often stored postings are pruned and then rescored as of the time.</summary>
    public static readonly TimeSpan HourlyInterval = TimeSpan.FromHours(1);

    private readonly Func<TimeProvider, HttpFetcher> _createFetcher;
    private readonly IngestScorer _scorer;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _saving = new(1, 1);
    private readonly CancellationTokenSource _stopSaving = new();
    private readonly IReadOnlyDictionary<string, CompiledDefinition> _definitions = BuiltInDefinitions.Load();
    private HttpFetcher? _fetcher;
    private FetchScheduler? _scheduler;
    private Pruner? _pruner;
    private TimeProvider? _time;
    private ITimer? _hourlyTimer;
    private volatile StoredProfile _profile = StoredProfile.Empty;
    private int _started;
    private int _disposed;
    private int _skippedPostings;
    private int _pruneFailures;
    private int _rescoreFailures;

    public AppHost()
        : this(time => new HttpFetcher(time: time))
    {
    }

    /// <param name="createFetcher">Makes the one fetcher the app uses; tests pass one that never reaches the network.</param>
    internal AppHost(Func<TimeProvider, HttpFetcher> createFetcher)
    {
        _createFetcher = createFetcher;
        _scorer = new IngestScorer(_ => Interlocked.Increment(ref _skippedPostings));
    }

    /// <summary>Raised on the thread pool after each board's run has been ingested, after rules or a profile were saved and after each hourly run.</summary>
    public event EventHandler<PostingsChangedEventArgs>? PostingsChanged;

    /// <summary>The open database, once <see cref="StartAsync"/> has opened it.</summary>
    public Database? Database { get; private set; }

    public PostingStore? Postings { get; private set; }

    public ScoreStore? Scores { get; private set; }

    public SourceStore? Sources { get; private set; }

    public SettingStore? Settings { get; private set; }

    public PostingViewStore? Views { get; private set; }

    /// <summary>What the person is looking for, as postings are scored now; empty until one is saved.</summary>
    public ProfileDocument CurrentProfile => _profile.Document;

    /// <summary>
    /// Why the stored profile couldn't be used, one entry per problem; empty when it could or there's none. It then counts
    /// as empty and stays stored as it is until another one is saved.
    /// </summary>
    public IReadOnlyList<string> ProfileProblems => _profile.Problems;

    /// <summary>Postings the scorer couldn't score since the host started.</summary>
    public int SkippedPostings => Volatile.Read(ref _skippedPostings);

    /// <summary>Hourly prunes that failed; a failure doesn't stop the next one.</summary>
    public int PruneFailures => Volatile.Read(ref _pruneFailures);

    /// <summary>Rescores that failed, hourly or after saving rules or a profile; the next hourly run tries again.</summary>
    public int RescoreFailures => Volatile.Read(ref _rescoreFailures);

    /// <summary>The fetch scheduler, once started.</summary>
    internal FetchScheduler? Scheduler => _scheduler;

    /// <summary>The latest hourly run, for tests to wait on.</summary>
    internal Task LastHourlyRun { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Opens the database (backing up and migrating it), installs the starter rules, scores every stored posting under
    /// the active rules and the stored profile as of now, prunes with the stored posting window, then starts fetching and the hourly prune and
    /// rescore, reporting each step. The caller runs it off the UI thread. A <see cref="SchemaTooNewException"/> propagates as is, with the file untouched;
    /// anything else propagates after what was opened is shut down.
    /// </summary>
    public async Task StartAsync(string? dataDirectoryOverride, TimeProvider time, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(time);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        if (Interlocked.Exchange(ref _started, 1) == 1)
        {
            throw new InvalidOperationException("The app host has already started.");
        }

        _time = time;
        try
        {
            progress?.Report("Opening the database");
            var database = Database = Database.Open(dataDirectoryOverride, time);
            var (postings, scores, sources) = (
                new PostingStore(database.Writer, database.Reader), new ScoreStore(database.Writer, database.Reader),
                new SourceStore(database.Writer, database.Reader, time));
            (Postings, Scores, Sources, Views) = (postings, scores, sources, new PostingViewStore(database.Writer, database.Reader));
            var settings = Settings = new SettingStore(database.Writer, database.Reader, time);

            progress?.Report("Installing the starter rules");
            await DefaultRuleSet.EnsureInstalledAsync(scores, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);

            progress?.Report("Scoring stored postings");
            Use(StoredProfile.Read(settings.Get(SettingStore.ProfileKey)));
            await postings.ScoreAllAsync(_scorer.Score, time.GetUtcNow(), cancellationToken: cancellationToken).ConfigureAwait(false);

            progress?.Report("Pruning old postings");
            _pruner = new Pruner(database.Writer);
            await _pruner.PruneAsync(time.GetUtcNow(), settings.PostingWindowDays, cancellationToken).ConfigureAwait(false);

            progress?.Report("Starting fetching");
            var fetcher = _fetcher = _createFetcher(time);
            var ingest = new PostingIngest(postings, time, PostingExtractor.Extract, _scorer.Score);
            var runner = new SourceRunner(sources, fetcher, _definitions, async (source, run, token) =>
            {
                var newCurated = await ingest.OnRunAsync(source, run, token).ConfigureAwait(false);
                PostingsChanged?.Invoke(this, newCurated.Count > 0 ? new(newCurated) : PostingsChangedEventArgs.NothingNew);
            }, time);
            var scheduler = _scheduler = new FetchScheduler(sources, runner.RunAsync, time);
            scheduler.Start();
            lock (_lock)
            {
                _hourlyTimer = time.CreateTimer(_ => StartHourlyRun(time), null, HourlyInterval, Timeout.InfiniteTimeSpan);
            }
        }
        catch
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Adds the board a pasted address, or a key with its definition id, names, and starts fetching it right away. A board
    /// already tracked under the same definition and key is returned unchanged, and input that isn't a board is
    /// rejected with a plain reason. Only after <see cref="StartAsync"/>; the store reads run off the calling thread.
    /// </summary>
    public async Task<AddBoardResult> AddBoardAsync(string text, string? definitionId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var (sources, scheduler) = (Sources, _scheduler);
        if (sources is null || scheduler is null)
        {
            throw new InvalidOperationException("The app host hasn't started.");
        }

        var board = BoardInput.Parse(text, definitionId, _definitions);
        if (!board.IsBoard)
        {
            return new(AddBoardOutcome.Rejected, null, board.Reason);
        }

        var existing = await Task.Run(() => sources.FindSource(board.DefinitionId, board.BoardKey), cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return new(AddBoardOutcome.AlreadyThere, existing.Id, null);
        }

        var id = await sources.AddSourceAsync(board.DefinitionId, board.BoardKey, null, cancellationToken).ConfigureAwait(false);
        // Refresh makes a new board due now. FetchNow isn't called as well: if the run had already started, it would
        // queue a second fetch of the same list right after.
        await Task.Run(scheduler.Refresh, cancellationToken).ConfigureAwait(false);
        return new(AddBoardOutcome.Added, id, null);
    }

    /// <summary>
    /// Turns a board on (active) or off (disabled), then reloads the scheduler so a board turned off stops being fetched
    /// and one turned on is fetched now. Only after <see cref="StartAsync"/>.
    /// </summary>
    public async Task SetBoardEnabledAsync(long id, bool enabled, CancellationToken cancellationToken = default)
    {
        var (sources, scheduler) = (Sources, _scheduler);
        if (sources is null || scheduler is null)
        {
            throw new InvalidOperationException("The app host hasn't started.");
        }

        await sources.SetStatusAsync(id, enabled ? SourceStatus.Active : SourceStatus.Disabled, cancellationToken).ConfigureAwait(false);
        await Task.Run(scheduler.Refresh, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Fetches an enabled board now; false if it isn't scheduled (turned off, unknown or not started).</summary>
    public bool FetchNow(long id) => _scheduler?.FetchNow(id) ?? false;

    /// <summary>
    /// Validates rules and, when they differ from the active ones, stores them as the new active version, scores every
    /// stored posting under them as of now, deletes older versions' scores and raises <see cref="PostingsChanged"/>.
    /// Rules that aren't valid store nothing. One save runs at a time. Once the rules are stored they stay: a failed
    /// rescore is counted in <see cref="RescoreFailures"/> and the next hourly run repairs it, and only shutting down
    /// stops it, for the next start to finish. Only after <see cref="StartAsync"/>; runs off the calling thread.
    /// </summary>
    public Task<SaveRulesResult> SaveRulesAsync(string json, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        return SaveRulesAsync(_ => json, cancellationToken);
    }

    /// <summary>
    /// Changes only the active rules' threshold and saves them as <see cref="SaveRulesAsync(string, CancellationToken)"/>
    /// does; the rest of the document keeps its text.
    /// </summary>
    public Task<SaveRulesResult> SetThresholdAsync(double threshold, CancellationToken cancellationToken = default) =>
        SaveRulesAsync(
            active => RuleSet.WithThreshold(active?.Document ?? throw new InvalidOperationException("There are no active rules."), threshold),
            cancellationToken);

    /// <summary>
    /// Validates a profile and, when it differs from the current one, stores it, scores every stored posting with it as of
    /// now and raises <see cref="PostingsChanged"/>. It takes its turn with <see cref="SaveRulesAsync(string, CancellationToken)"/>
    /// and treats failures and shutting down the same way: once stored, the profile stays.
    /// </summary>
    public Task<SaveProfileResult> SaveProfileAsync(ProfileDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        return SaveAsync(async (time, linked, stopping) =>
        {
            var errors = Profile.Validate(document);
            if (errors.Count > 0)
            {
                return new SaveProfileResult(SaveProfileOutcome.Rejected, errors);
            }

            var json = Profile.Encode(document);
            if (_profile.Problems.Count == 0 && json == Profile.Encode(_profile.Document))
            {
                return new SaveProfileResult(SaveProfileOutcome.Unchanged, []);
            }

            await (Settings ?? throw NotStarted()).SetAsync(SettingStore.ProfileKey, json, linked).ConfigureAwait(false);

            // In use before the rescore starts, so a board's postings scored meanwhile are either scored with it or rescored.
            Use(StoredProfile.Read(json));
            await RescoreAndTellAsync(time, stopping).ConfigureAwait(false);
            return new SaveProfileResult(SaveProfileOutcome.Saved, []);
        }, cancellationToken);
    }

    /// <summary>The loaded definitions' ids and names, by name, for choosing a key's board type.</summary>
    public IReadOnlyList<(string Id, string Name)> BoardTypes =>
        [.. _definitions.Values.Select(d => (d.Definition.Id ?? "", d.Definition.Name ?? "")).OrderBy(t => t.Item2, StringComparer.CurrentCulture)];

    /// <summary>The loaded definitions' credit lines, for the Credits page.</summary>
    public IEnumerable<string> Credits => _definitions.Values.Select(d => d.Definition.Credit ?? "");

    /// <summary>Every board with its last run, for the Sources page; empty before <see cref="StartAsync"/>. The caller runs it off the UI thread.</summary>
    public IReadOnlyList<BoardStatus> ListBoards() =>
        Sources?.ListWithLastRun().Select(row => BoardStatus.From(row, _definitions)).ToList() ?? [];

    /// <summary>Stops a running save and the hourly run, then the scheduler, the fetcher and the database. Safe to call twice and after a failed start.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        // Stops a save between batches and waits for it; keeping its turn stops any later one.
        await _stopSaving.CancelAsync().ConfigureAwait(false);
        await _saving.WaitAsync().ConfigureAwait(false);

        // Under the lock a timer callback takes, so no hourly run can start after the last one is read here.
        Task lastRun;
        lock (_lock)
        {
            _hourlyTimer?.Dispose();
            _hourlyTimer = null;
            lastRun = LastHourlyRun;
        }

        await lastRun.ConfigureAwait(false);
        if (_scheduler is { } scheduler)
        {
            await scheduler.DisposeAsync().ConfigureAwait(false);
        }

        _fetcher?.Dispose();
        if (Database is { } database)
        {
            await database.DisposeAsync().ConfigureAwait(false);
        }
    }

    // The hourly timer's callback: starts a run unless disposal has begun. Disposal sets its flag before taking this
    // lock, so a run either starts before disposal reads the last one or doesn't start at all.
    private void StartHourlyRun(TimeProvider time)
    {
        lock (_lock)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                LastHourlyRun = HourlyRunAsync(time);
            }
        }
    }

    // The one path that changes the rules. The change is made from the active version while no other save runs, so two
    // changes at once can't lose either.
    private Task<SaveRulesResult> SaveRulesAsync(Func<RuleSetVersion?, string> change, CancellationToken cancellationToken) =>
        SaveAsync(async (time, linked, stopping) =>
        {
            var scores = Scores ?? throw NotStarted();
            var active = scores.GetActiveRuleSet();
            var json = change(active);
            if (!RuleSet.TryLoad(Encoding.UTF8.GetBytes(json), out var document, out var errors))
            {
                return new SaveRulesResult(SaveRulesOutcome.Rejected, errors);
            }

            if (json == active?.Document)
            {
                return new SaveRulesResult(SaveRulesOutcome.Unchanged, []);
            }

            await scores.AddActiveRuleSetVersionAsync(document.Name ?? "", json, time.GetUtcNow(), linked).ConfigureAwait(false);
            await RescoreAndTellAsync(time, stopping).ConfigureAwait(false);
            return new SaveRulesResult(SaveRulesOutcome.Saved, []);
        }, cancellationToken);

    // Runs one save at a time, of rules or a profile, off the calling thread. The first token stops a save before it has
    // stored anything, when the caller cancels or the app shuts down; the second, for the rescore, only on shutdown.
    private async Task<T> SaveAsync<T>(Func<TimeProvider, CancellationToken, CancellationToken, Task<T>> save, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        if (_scheduler is null || _time is not { } time)
        {
            throw NotStarted();
        }

        var stopping = _stopSaving.Token;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopping);
        await _saving.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => save(time, linked.Token, stopping), linked.Token).ConfigureAwait(false);
        }
        finally
        {
            _saving.Release();
        }
    }

    private static InvalidOperationException NotStarted() => new("The app host hasn't started.");

    private void Use(StoredProfile profile)
    {
        _scorer.Profile = CompiledProfile.Compile(profile.Document);
        _profile = profile;
    }

    private async Task RescoreAndTellAsync(TimeProvider time, CancellationToken stopping)
    {
        await RescoreAsync(time, stopping).ConfigureAwait(false);
        if (!stopping.IsCancellationRequested)
        {
            PostingsChanged?.Invoke(this, PostingsChangedEventArgs.NothingNew);
        }
    }

    // Scores every stored posting under the active rules as of now, then deletes other versions' scores. A failure is
    // counted, never thrown, and the next hourly run starts over; shutting down isn't a failure, as every start rescores.
    private async Task RescoreAsync(TimeProvider time, CancellationToken stopping)
    {
        try
        {
            if (Postings is { } postings && Scores is { } scores)
            {
                await postings.ScoreAllAsync(_scorer.Score, time.GetUtcNow(), cancellationToken: stopping).ConfigureAwait(false);
                await scores.DeleteOldScoresAsync(cancellationToken: stopping).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Shutdown.
        }
#pragma warning disable CA1031 // A failed rescore must not stop the app or later runs; it's counted.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            Interlocked.Increment(ref _rescoreFailures);
        }
    }

    // One hourly run: prune with the posting window stored now, then rescore every stored posting as of now, so scores
    // that depend on age stay current, and delete older rules' scores, then tell the lists. Each failure is counted,
    // never thrown, and doesn't skip the other step; the timer is one-shot and re-armed here, so runs never overlap.
    private async Task HourlyRunAsync(TimeProvider time)
    {
        try
        {
            if (_pruner is { } pruner && Settings is { } settings)
            {
                await pruner.PruneAsync(time.GetUtcNow(), settings.PostingWindowDays).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // A failed prune must not stop the app or later runs; it's counted.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            Interlocked.Increment(ref _pruneFailures);
        }

        await RescoreAsync(time, CancellationToken.None).ConfigureAwait(false);
        PostingsChanged?.Invoke(this, PostingsChangedEventArgs.NothingNew);
        lock (_lock)
        {
            _hourlyTimer?.Change(HourlyInterval, Timeout.InfiniteTimeSpan);
        }
    }

    // The profile in use and why the stored one couldn't be, swapped together.
    private sealed record StoredProfile(ProfileDocument Document, IReadOnlyList<string> Problems)
    {
        public static StoredProfile Empty { get; } = new(new ProfileDocument(1), []);

        public static StoredProfile Read(string? json) =>
            json is null ? Empty : Profile.TryLoadStored(json, out var document, out var errors) ? new(document, []) : Empty with { Problems = errors };
    }
}
