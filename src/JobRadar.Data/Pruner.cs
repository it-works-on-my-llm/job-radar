namespace JobRadar.Data;

/// <summary>What one prune removed, and how many free pages the incremental vacuum gave back.</summary>
public sealed record PruneCounts(int Postings, int Seen, int Descriptions, int FetchRuns, long PagesFreed);

/// <summary>
/// Deletes what the app no longer needs, in small batches so the writer is never held long, then
/// reclaims the freed pages. Seen keys outlive their postings, so a posting still listed is never new again.
/// </summary>
public sealed class Pruner
{
    public const int DefaultWindowDays = 7;
    public const int SeenRetentionDays = 365;
    public const int FetchRunRetentionDays = 30;
    public const int DefaultBatchSize = 5000;
    private const long SecondsPerDay = 86_400;

    private readonly WriterService _writer;
    private readonly int _batchSize;

    /// <param name="batchSize">Rows deleted per transaction at most.</param>
    public Pruner(WriterService writer, int batchSize = DefaultBatchSize)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        (_writer, _batchSize) = (writer, batchSize);
    }

    /// <summary>
    /// Deletes, in order: unpinned postings first seen more than <paramref name="windowDays"/> days ago; seen
    /// rows last seen more than 365 days ago that no posting references; descriptions no posting references;
    /// and fetch runs finished more than 30 days ago, except each source's newest complete run. Then runs the
    /// incremental vacuum until no free pages remain or a step frees nothing.
    /// </summary>
    public async Task<PruneCounts> PruneAsync(DateTimeOffset now, int windowDays = DefaultWindowDays, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(windowDays);
        var at = now.ToUnixTimeSeconds();
        var (postingCutoff, seenCutoff, runCutoff) = (at - (windowDays * SecondsPerDay), (at / SecondsPerDay) - SeenRetentionDays, at - (FetchRunRetentionDays * SecondsPerDay));
        var batch = _batchSize;

        var postings = await InBatchesAsync(c => Db.Execute(c, $"""
            DELETE FROM posting WHERE id IN (SELECT id FROM posting WHERE pinned = 0 AND first_seen_at < {postingCutoff} LIMIT {batch});
            """), cancellationToken).ConfigureAwait(false);
        var seen = await InBatchesAsync(c => Db.Execute(c, $"""
            DELETE FROM seen WHERE key IN (
                SELECT key FROM seen WHERE last_seen_day < {seenCutoff}
                AND NOT EXISTS (SELECT 1 FROM posting WHERE posting.seen_key = seen.key) LIMIT {batch});
            """), cancellationToken).ConfigureAwait(false);
        var descriptions = await InBatchesAsync(c => Db.Execute(c, $"""
            DELETE FROM description WHERE hash IN (
                SELECT hash FROM description
                WHERE hash NOT IN (SELECT description_hash FROM posting WHERE description_hash IS NOT NULL) LIMIT {batch});
            """), cancellationToken).ConfigureAwait(false);
        var runs = await InBatchesAsync(c => Db.Execute(c, $"""
            DELETE FROM fetch_run WHERE id IN (
                SELECT id FROM fetch_run r WHERE finished_at < {runCutoff}
                AND NOT (complete = 1 AND NOT EXISTS (
                    SELECT 1 FROM fetch_run n WHERE n.source_id = r.source_id AND n.complete = 1
                    AND (n.finished_at > r.finished_at OR (n.finished_at = r.finished_at AND n.id > r.id))))
                LIMIT {batch});
            """), cancellationToken).ConfigureAwait(false);

        return new(postings, seen, descriptions, runs, await VacuumAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Runs a delete, one transaction per batch, until a batch deletes fewer rows than the batch size.</summary>
    private async Task<int> InBatchesAsync(Func<Microsoft.Data.Sqlite.SqliteConnection, int> deleteBatch, CancellationToken cancellationToken)
    {
        var total = 0;
        int deleted;
        do
        {
            deleted = await _writer.WriteAsync(deleteBatch, cancellationToken).ConfigureAwait(false);
            total += deleted;
        }
        while (deleted >= _batchSize);

        return total;
    }

    /// <summary>Gives free pages back, one writer call per step of at most 1,000 pages; returns the pages freed.</summary>
    private async Task<long> VacuumAsync(CancellationToken cancellationToken)
    {
        long? first = null;
        while (true)
        {
            var (before, after) = await _writer.WriteAsync(c =>
            {
                var free = Db.MaintenanceScalar(c, MaintenancePragma.FreelistCount);
                if (free > 0)
                {
                    Db.RunMaintenance(c, MaintenancePragma.IncrementalVacuumStep);
                }

                return (free, Db.MaintenanceScalar(c, MaintenancePragma.FreelistCount));
            }, cancellationToken).ConfigureAwait(false);
            first ??= before;
            if (after == 0 || after >= before)
            {
                return first.Value - after;
            }
        }
    }
}
