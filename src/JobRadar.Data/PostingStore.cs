using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace JobRadar.Data;

/// <summary>One posting from a run. DescriptionData is the stored description, null exactly when DescriptionHash is.</summary>
public sealed record IncomingPosting(
    long SeenKey, string SourceJobId, string Title, string ListingUrl, byte[]? DescriptionHash, byte[]? DescriptionData);

/// <summary>What one ingest did: new and reposted postings, ones seen again, and ones closed or reopened.</summary>
public sealed record IngestCounts(int New, int Reposted, int Seen, int Closed, int Reopened);

/// <summary>A stored posting with its seen row's dismissed flag.</summary>
public sealed record PostingRow(
    long Id, long SourceId, long SeenKey, string SourceJobId, string Title, string ListingUrl, byte[]? DescriptionHash,
    DateTimeOffset FirstSeenAt, DateTimeOffset LastSeenAt, DateTimeOffset? ClosedAt, bool Reposted, bool Pinned, bool Dismissed);

/// <summary>Stores postings and remembers seen keys. Writes go through the writer, reads through the reader.</summary>
public sealed class PostingStore(WriterService writer, DatabaseReader reader)
{
    public const int DefaultGraceDays = 60;
    private const long SecondsPerDay = 86_400;

    /// <summary>
    /// Ingests one board's run in a single immediate transaction. A key unseen before is new. One last seen
    /// within <paramref name="graceDays"/> days is the same posting: its last-seen values move at most once a
    /// day, changed fields are updated, and a closed posting reopens. A longer gap is a repost: the posting is
    /// reset with reposted set, and the key keeps its first-seen day and dismissal. Only a complete run closes
    /// this board's open postings that it no longer lists.
    /// </summary>
    public Task<IngestCounts> IngestAsync(
        long sourceId, IReadOnlyList<IncomingPosting> postings, bool complete, DateTimeOffset now, int graceDays = DefaultGraceDays,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(postings);
        ArgumentOutOfRangeException.ThrowIfNegative(graceDays);
        var (at, today) = (now.ToUnixTimeSeconds(), now.ToUnixTimeSeconds() / SecondsPerDay);
        return writer.WriteAsync(c =>
        {
            int created = 0, reposted = 0, seen = 0, reopened = 0;
            foreach (var p in postings)
            {
                if (p.DescriptionHash is { } hash)
                {
                    // ON CONFLICT DO NOTHING ignores only a duplicate hash; a bad hash or missing data still fails the batch.
                    Db.Execute(c, $"INSERT INTO description (hash, data) VALUES ({hash}, {p.DescriptionData}) ON CONFLICT (hash) DO NOTHING;");
                }

                var lastSeenDay = Db.ScalarInt64(c, $"SELECT last_seen_day FROM seen WHERE key = {p.SeenKey};");
                if (lastSeenDay is null)
                {
                    Db.Execute(c, $"INSERT INTO seen (key, first_seen_day, last_seen_day) VALUES ({p.SeenKey}, {today}, {today});");
                    Upsert(c, sourceId, p, at, reposted: false);
                    created++;
                }
                else if (today - lastSeenDay <= graceDays)
                {
                    Db.Execute(c, $"UPDATE seen SET last_seen_day = {today} WHERE key = {p.SeenKey} AND last_seen_day < {today};");
                    reopened += SeenAgain(c, sourceId, p, at, today);
                    seen++;
                }
                else
                {
                    Db.Execute(c, $"UPDATE seen SET last_seen_day = {today} WHERE key = {p.SeenKey};");
                    Upsert(c, sourceId, p, at, reposted: true);
                    reposted++;
                }
            }

            var closed = complete
                ? Db.Execute(c, $"""
                    UPDATE posting SET closed_at = {at}
                    WHERE source_id = {sourceId} AND closed_at IS NULL AND source_job_id NOT IN (SELECT value FROM json_each({JsonArray(postings)}));
                    """)
                : 0;
            return new IngestCounts(created, reposted, seen, closed, reopened);
        }, cancellationToken);
    }

    /// <summary>
    /// For a run answered by 304: marks the board's open postings as seen now, moving each posting's
    /// last_seen_at and its seen row's last_seen_day only when their day is earlier. Returns the postings touched.
    /// </summary>
    public Task<int> TouchOpenAsync(long sourceId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var (at, today) = (now.ToUnixTimeSeconds(), now.ToUnixTimeSeconds() / SecondsPerDay);
        return writer.WriteAsync(c =>
        {
            Db.Execute(c, $"""
                UPDATE seen SET last_seen_day = {today}
                WHERE last_seen_day < {today} AND key IN (SELECT seen_key FROM posting WHERE source_id = {sourceId} AND closed_at IS NULL);
                """);
            return Db.Execute(c, $"""
                UPDATE posting SET last_seen_at = {at}
                WHERE source_id = {sourceId} AND closed_at IS NULL AND last_seen_at / {SecondsPerDay} < {today};
                """);
        }, cancellationToken);
    }

    public Task SetDismissedAsync(long seenKey, bool dismissed, CancellationToken cancellationToken = default) =>
        writer.WriteAsync(c => Db.Execute(c, $"UPDATE seen SET dismissed = {dismissed} WHERE key = {seenKey};"), cancellationToken);

    public Task SetPinnedAsync(long postingId, bool pinned, CancellationToken cancellationToken = default) =>
        writer.WriteAsync(c => Db.Execute(c, $"UPDATE posting SET pinned = {pinned} WHERE id = {postingId};"), cancellationToken);

    /// <summary>A board's postings, open and closed, in the order they were first stored.</summary>
    public IReadOnlyList<PostingRow> ListBySource(long sourceId) =>
        reader.Read(c => Db.Query(c, $"""
            SELECT p.id, p.source_id, p.seen_key, p.source_job_id, p.title, p.listing_url, p.description_hash,
                   p.first_seen_at, p.last_seen_at, p.closed_at, p.reposted, p.pinned, coalesce(s.dismissed, 0)
            FROM posting p LEFT JOIN seen s ON s.key = p.seen_key WHERE p.source_id = {sourceId} ORDER BY p.id;
            """, Map));

    /// <summary>
    /// The same posting listed again. A row pruned since is left out; otherwise last_seen_at moves only on a
    /// later day, fields are written only when they differ, and a closed row reopens. Returns 1 if it reopened.
    /// </summary>
    private static int SeenAgain(SqliteConnection c, long sourceId, IncomingPosting p, long at, long today)
    {
        Db.Execute(c, $"""
            UPDATE posting SET last_seen_at = {at}
            WHERE source_id = {sourceId} AND source_job_id = {p.SourceJobId} AND last_seen_at / {SecondsPerDay} < {today};
            """);
        Db.Execute(c, $"""
            UPDATE posting SET title = {p.Title}, listing_url = {p.ListingUrl}, description_hash = {p.DescriptionHash}
            WHERE source_id = {sourceId} AND source_job_id = {p.SourceJobId}
              AND (title IS NOT {p.Title} OR listing_url IS NOT {p.ListingUrl} OR description_hash IS NOT {p.DescriptionHash});
            """);
        return Db.Execute(c, $"UPDATE posting SET closed_at = NULL WHERE source_id = {sourceId} AND source_job_id = {p.SourceJobId} AND closed_at IS NOT NULL;");
    }

    /// <summary>Inserts the posting, or resets an existing row to look first seen now. Pinned is kept.</summary>
    private static void Upsert(SqliteConnection c, long sourceId, IncomingPosting p, long at, bool reposted) =>
        Db.Execute(c, $"""
            INSERT INTO posting (source_id, seen_key, source_job_id, title, listing_url, description_hash, first_seen_at, last_seen_at, reposted)
            VALUES ({sourceId}, {p.SeenKey}, {p.SourceJobId}, {p.Title}, {p.ListingUrl}, {p.DescriptionHash}, {at}, {at}, {reposted})
            ON CONFLICT (source_id, source_job_id) DO UPDATE SET
                seen_key = excluded.seen_key, title = excluded.title, listing_url = excluded.listing_url,
                description_hash = excluded.description_hash, first_seen_at = excluded.first_seen_at,
                last_seen_at = excluded.last_seen_at, closed_at = NULL, reposted = excluded.reposted;
            """);

    /// <summary>The batch's job ids as one JSON array, so the close query binds a single parameter.</summary>
    private static string JsonArray(IReadOnlyList<IncomingPosting> postings)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();
            foreach (var p in postings)
            {
                json.WriteStringValue(p.SourceJobId);
            }

            json.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static PostingRow Map(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetString(3), r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : (byte[])r.GetValue(6),
        DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(7)), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(8)),
        r.IsDBNull(9) ? null : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(9)), r.GetInt64(10) == 1, r.GetInt64(11) == 1, r.GetInt64(12) == 1);
}
