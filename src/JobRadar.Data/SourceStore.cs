using Microsoft.Data.Sqlite;

namespace JobRadar.Data;

/// <summary>A tracked board's state. The numbers are stored and must never change.</summary>
public enum SourceStatus
{
    Discovered = 0,
    Active = 1,
    Disabled = 2,
}

/// <summary>A tracked board: one definition and board key.</summary>
public sealed record SourceRow(
    long Id, string DefinitionId, string BoardKey, string? DisplayName, SourceStatus Status, bool Starred,
    string? ETag, string? LastModified, DateTimeOffset CreatedAt);

/// <summary>
/// One list run of a source. StopReason and Failure hold the fixed stored numbers of the sources
/// library's StopReason and FetchOutcome; StatusCode 304 marks a run answered by Not Modified, and a failed run
/// holds the failing page's status, if it had one.
/// </summary>
public sealed record FetchRunRecord(
    long SourceId, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, int Pages, int Postings, int Skipped,
    bool Complete, int StopReason, int? Failure, int? StatusCode);

/// <summary>A tracked board with its newest run of any kind, or null if it has never run.</summary>
public sealed record SourceWithLastRun(SourceRow Source, FetchRunRecord? LastRun);

/// <summary>Adds and lists tracked boards and saves their runs. Writes go through the writer, reads through the reader.</summary>
public sealed class SourceStore(WriterService writer, DatabaseReader reader, TimeProvider? time = null)
{
    private const int NotModified = 304;
    private const long SecondsPerDay = 86_400;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Adds an active board and returns its id; a board already tracked returns its existing id.</summary>
    public Task<long> AddSourceAsync(string definitionId, string boardKey, string? displayName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(definitionId);
        ArgumentException.ThrowIfNullOrEmpty(boardKey);
        var createdAt = _time.GetUtcNow().ToUnixTimeSeconds();
        return writer.WriteAsync(c =>
        {
            Db.Execute(c, $"INSERT INTO source (definition_id, board_key, display_name, created_at) VALUES ({definitionId}, {boardKey}, {displayName}, {createdAt}) ON CONFLICT (definition_id, board_key) DO NOTHING;");
            return Db.ScalarInt64(c, $"SELECT id FROM source WHERE definition_id = {definitionId} AND board_key = {boardKey};")
                ?? throw new InvalidOperationException("The source row is missing after insert.");
        }, cancellationToken);
    }

    /// <summary>The board with this definition and key, compared exactly, or null if it isn't tracked.</summary>
    public SourceRow? FindSource(string definitionId, string boardKey) =>
        reader.Read(c => Db.Query(c, $"SELECT id, definition_id, board_key, display_name, status, starred, etag, last_modified, created_at FROM source WHERE definition_id = {definitionId} AND board_key = {boardKey};", MapSource)).SingleOrDefault();

    /// <summary>Every board whatever its status, starred first, then in the order they were added, each with its newest run.</summary>
    public IReadOnlyList<SourceWithLastRun> ListWithLastRun() =>
        reader.Read(c => Db.Query(c, $"""
            SELECT s.id, s.definition_id, s.board_key, s.display_name, s.status, s.starred, s.etag, s.last_modified, s.created_at,
                   r.source_id, r.started_at, r.finished_at, r.pages, r.postings, r.skipped, r.complete, r.stop_reason, r.failure, r.status_code
            FROM source s
            LEFT JOIN fetch_run r ON r.id = (SELECT id FROM fetch_run WHERE source_id = s.id ORDER BY finished_at DESC, id DESC LIMIT 1)
            ORDER BY s.starred DESC, s.id;
            """, r => new SourceWithLastRun(MapSource(r), r.IsDBNull(9) ? null : MapRun(r, 9))));

    public SourceRow? GetSource(long id) =>
        reader.Read(c => Db.Query(c, $"SELECT id, definition_id, board_key, display_name, status, starred, etag, last_modified, created_at FROM source WHERE id = {id};", MapSource)).SingleOrDefault();

    /// <summary>Active boards, starred first, then in the order they were added.</summary>
    public IReadOnlyList<SourceRow> ListActive() =>
        reader.Read(c => Db.Query(c, $"SELECT id, definition_id, board_key, display_name, status, starred, etag, last_modified, created_at FROM source WHERE status = 1 ORDER BY starred DESC, id;", MapSource));

    public Task SetStatusAsync(long id, SourceStatus status, CancellationToken cancellationToken = default) =>
        writer.WriteAsync(c => Db.Execute(c, $"UPDATE source SET status = {(int)status} WHERE id = {id};"), cancellationToken);

    public Task SetStarredAsync(long id, bool starred, CancellationToken cancellationToken = default) =>
        writer.WriteAsync(c => Db.Execute(c, $"UPDATE source SET starred = {starred} WHERE id = {id};"), cancellationToken);

    /// <summary>
    /// Saves a run and returns its id. In the same transaction, a complete run that wasn't a 304
    /// stores the given validators if it was one page and clears them if it was more: a 304 for
    /// the first page can't prove later pages are unchanged. A 304 or incomplete run keeps them.
    /// </summary>
    public Task<long> SaveRunAsync(FetchRunRecord run, string? etag, string? lastModified, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        return writer.WriteAsync(c =>
        {
            var id = Db.ScalarInt64(c, $"""
                INSERT INTO fetch_run (source_id, started_at, finished_at, pages, postings, skipped, complete, stop_reason, failure, status_code)
                VALUES ({run.SourceId}, {run.StartedAt.ToUnixTimeSeconds()}, {run.FinishedAt.ToUnixTimeSeconds()}, {run.Pages}, {run.Postings}, {run.Skipped}, {run.Complete}, {run.StopReason}, {run.Failure}, {run.StatusCode})
                RETURNING id;
                """) ?? throw new InvalidOperationException("The run insert returned no id.");
            if (run.Complete && run.StatusCode != NotModified)
            {
                var single = run.Pages == 1;
                Db.Execute(c, $"UPDATE source SET etag = {(single ? etag : null)}, last_modified = {(single ? lastModified : null)} WHERE id = {run.SourceId};");
            }

            return id;
        }, cancellationToken);
    }

    /// <summary>Whether the board had a complete run on <paramref name="now"/>'s UTC day that wasn't answered by 304.</summary>
    public bool HadFullRunToday(long sourceId, DateTimeOffset now)
    {
        var start = now.ToUnixTimeSeconds() / SecondsPerDay * SecondsPerDay;
        return reader.Read(c => Db.ScalarInt64(c, $"""
            SELECT EXISTS (SELECT 1 FROM fetch_run WHERE source_id = {sourceId} AND complete = 1 AND status_code IS NOT {NotModified}
                           AND finished_at >= {start} AND finished_at < {start + SecondsPerDay});
            """)) == 1;
    }

    /// <summary>The newest complete run of a board, or null if it has none.</summary>
    public FetchRunRecord? LastCompleteRun(long sourceId) =>
        reader.Read(c => Db.Query(c, $"""
            SELECT source_id, started_at, finished_at, pages, postings, skipped, complete, stop_reason, failure, status_code
            FROM fetch_run WHERE source_id = {sourceId} AND complete = 1 ORDER BY finished_at DESC, id DESC LIMIT 1;
            """, r => MapRun(r, 0))).SingleOrDefault();

    private static SourceRow MapSource(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), (SourceStatus)r.GetInt32(4), r.GetInt64(5) == 1,
        r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(8)));

    // The run's ten columns, starting at column `at`.
    private static FetchRunRecord MapRun(SqliteDataReader r, int at) => new(
        r.GetInt64(at), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(at + 1)), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(at + 2)),
        r.GetInt32(at + 3), r.GetInt32(at + 4), r.GetInt32(at + 5), r.GetInt64(at + 6) == 1, r.GetInt32(at + 7),
        r.IsDBNull(at + 8) ? null : r.GetInt32(at + 8), r.IsDBNull(at + 9) ? null : r.GetInt32(at + 9));
}
