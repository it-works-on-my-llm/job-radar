using JobRadar.Data;
using JobRadar.Sources.Http;

namespace JobRadar.Sources;

/// <summary>
/// Runs one board for the scheduler: walks its list, saves the run and hands the postings on. The
/// saved validators are sent only after a full run earlier the same UTC day, so each board's first
/// run of a day lists everything.
/// </summary>
public sealed class SourceRunner
{
    private const int NotModified = 304;

    private readonly SourceStore _store;
    private readonly HttpFetcher _fetcher;
    private readonly IReadOnlyDictionary<string, CompiledDefinition> _definitions;
    private readonly Func<SourceRow, ListRun, CancellationToken, Task> _onRun;
    private readonly TimeProvider _time;

    /// <param name="definitions">The loaded definitions, by id.</param>
    /// <param name="onRun">Where a saved run's postings go next.</param>
    public SourceRunner(
        SourceStore store, HttpFetcher fetcher, IReadOnlyDictionary<string, CompiledDefinition> definitions,
        Func<SourceRow, ListRun, CancellationToken, Task> onRun, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(fetcher);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(onRun);
        (_store, _fetcher, _definitions, _onRun, _time) = (store, fetcher, definitions, onRun, time ?? TimeProvider.System);
    }

    /// <summary>
    /// Runs a board; matches the scheduler's delegate. Cancellation propagates (the scheduler
    /// treats it as shutdown), and a cancelled run isn't saved.
    /// </summary>
    public async Task RunAsync(SourceRow source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var started = _time.GetUtcNow();
        if (!_definitions.TryGetValue(source.DefinitionId, out var definition))
        {
            // Recorded as a failed run; there's nothing to hand on.
            var failed = new FetchRunRecord(source.Id, started, started, 0, 0, 0, false, (int)StopReason.FailedPage, (int)FetchOutcome.BuildError, null);
            await _store.SaveRunAsync(failed, null, null, cancellationToken).ConfigureAwait(false);
            return;
        }

        // The scheduler's row was read when it loaded the board, so take the validators the last
        // run saved. Without a complete, non-304 run today, send none: a daily full list keeps the
        // seen dates of every listed posting fresh, including ones whose rows were pruned.
        var saved = _store.GetSource(source.Id) ?? source;
        var conditional = !_store.HadFullRunToday(source.Id, started) || (saved.ETag is null && saved.LastModified is null)
            ? null
            : new ConditionalHeaders(saved.ETag, saved.LastModified);
        var run = await ListFetcher.FetchAsync(definition, source.BoardKey, _fetcher, conditional, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        // 304 marks a not-modified run, so the store keeps the board's validators; a failed page's own status is kept
        // so the Sources page can show it.
        var record = new FetchRunRecord(
            source.Id, started, _time.GetUtcNow(), run.Pages, run.Postings.Count, run.Skipped, run.Complete,
            (int)run.StopReason, (int?)run.Failure, run.NotModified ? NotModified : run.FailureStatusCode);
        await _store.SaveRunAsync(record, run.ETag, run.LastModified, cancellationToken).ConfigureAwait(false);
        await _onRun(source, run, cancellationToken).ConfigureAwait(false);
    }
}
