using JobRadar.Data;
using JobRadar.Extraction;
using JobRadar.Rating;
using JobRadar.Sources;
using JobRadar.Sources.Http;

namespace JobRadar.App;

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
    private readonly IReadOnlyDictionary<string, CompiledDefinition> _definitions = BuiltInDefinitions.Load();
    private HttpFetcher? _fetcher;
    private FetchScheduler? _scheduler;
    private Pruner? _pruner;
    private ITimer? _hourlyTimer;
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

    /// <summary>Raised on the thread pool after each board's run has been ingested and after each hourly run.</summary>
    public event EventHandler? PostingsChanged;

    /// <summary>The open database, once <see cref="StartAsync"/> has opened it.</summary>
    public Database? Database { get; private set; }

    public PostingStore? Postings { get; private set; }

    public ScoreStore? Scores { get; private set; }

    public SourceStore? Sources { get; private set; }

    public SettingStore? Settings { get; private set; }

    public PostingViewStore? Views { get; private set; }

    /// <summary>Postings the scorer couldn't score since the host started.</summary>
    public int SkippedPostings => Volatile.Read(ref _skippedPostings);

    /// <summary>Hourly prunes that failed; a failure doesn't stop the next one.</summary>
    public int PruneFailures => Volatile.Read(ref _pruneFailures);

    /// <summary>Hourly rescores that failed; a failure doesn't stop the next one.</summary>
    public int RescoreFailures => Volatile.Read(ref _rescoreFailures);

    /// <summary>The fetch scheduler, once started.</summary>
    internal FetchScheduler? Scheduler => _scheduler;

    /// <summary>The latest hourly run, for tests to wait on.</summary>
    internal Task LastHourlyRun { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Opens the database (backing up and migrating it), installs the starter rules, scores every stored posting under
    /// the active rules as of now, prunes with the stored posting window, then starts fetching and the hourly prune and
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
            await postings.ScoreAllAsync(_scorer.Score, time.GetUtcNow(), cancellationToken: cancellationToken).ConfigureAwait(false);

            progress?.Report("Pruning old postings");
            _pruner = new Pruner(database.Writer);
            await _pruner.PruneAsync(time.GetUtcNow(), settings.PostingWindowDays, cancellationToken).ConfigureAwait(false);

            progress?.Report("Starting fetching");
            var fetcher = _fetcher = _createFetcher(time);
            var ingest = new PostingIngest(postings, time, PostingExtractor.Extract, _scorer.Score);
            var runner = new SourceRunner(sources, fetcher, _definitions, async (source, run, token) =>
            {
                await ingest.OnRunAsync(source, run, token).ConfigureAwait(false);
                PostingsChanged?.Invoke(this, EventArgs.Empty);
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

    /// <summary>The loaded definitions' ids and names, by name, for choosing a key's board type.</summary>
    public IReadOnlyList<(string Id, string Name)> BoardTypes =>
        [.. _definitions.Values.Select(d => (d.Definition.Id ?? "", d.Definition.Name ?? "")).OrderBy(t => t.Item2, StringComparer.CurrentCulture)];

    /// <summary>Every board with its last run, for the Sources page; empty before <see cref="StartAsync"/>. The caller runs it off the UI thread.</summary>
    public IReadOnlyList<BoardStatus> ListBoards() =>
        Sources?.ListWithLastRun().Select(row => BoardStatus.From(row, _definitions)).ToList() ?? [];

    /// <summary>Stops the hourly run, then the scheduler, the fetcher and the database. Safe to call twice and after a failed start.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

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

    // One hourly run: prune with the posting window stored now, then rescore every stored posting as of now, so scores
    // that depend on age stay current, then tell the lists. Each failure is counted, never thrown, and doesn't skip the other step; the timer is one-shot
    // and re-armed here, so runs, and the prunes and rescores in them, never overlap.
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

        try
        {
            if (Postings is { } postings)
            {
                await postings.ScoreAllAsync(_scorer.Score, time.GetUtcNow()).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // A failed rescore must not stop the app or later runs; it's counted.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            Interlocked.Increment(ref _rescoreFailures);
        }

        PostingsChanged?.Invoke(this, EventArgs.Empty);
        lock (_lock)
        {
            _hourlyTimer?.Change(HourlyInterval, Timeout.InfiniteTimeSpan);
        }
    }
}
