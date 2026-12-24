using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace JobRadar.Data;

/// <summary>
/// One posting from a run. DescriptionData is the stored description, null exactly when DescriptionHash is.
/// Fields are the extracted fields; null leaves the stored ones as they are.
/// </summary>
public sealed record IncomingPosting(
    long SeenKey, string SourceJobId, string Title, string ListingUrl, byte[]? DescriptionHash, byte[]? DescriptionData,
    PostingFields? Fields = null);

/// <summary>What one ingest did: new and reposted postings, ones seen again, and ones closed or reopened.</summary>
public sealed record IngestCounts(int New, int Reposted, int Seen, int Closed, int Reopened);

/// <summary>
/// An ingest's counts, and the ids of the postings it brought in, new or reposted, that are Curated under the active rule
/// set and not dismissed.
/// </summary>
public sealed record IngestResult(IngestCounts Counts, IReadOnlyList<long> NewCurated);

/// <summary>A stored posting with its seen row's dismissed flag.</summary>
public sealed record PostingRow(
    long Id, long SourceId, long SeenKey, string SourceJobId, string Title, string ListingUrl, byte[]? DescriptionHash,
    DateTimeOffset FirstSeenAt, DateTimeOffset LastSeenAt, DateTimeOffset? ClosedAt, bool Reposted, bool Pinned, bool Dismissed);

/// <summary>
/// A stored posting as scoring reads it, just after ingest wrote it. Title is the clean title when there is one.
/// DescriptionData is the stored description. Workplace and SalaryPeriod are the 0004 codes, salary amounts are
/// minor units, EffectiveAt is UTC Unix seconds and Locations is a JSON array of strings.
/// </summary>
public sealed record ScoringCandidate(
    long PostingId, string Title, byte[]? DescriptionData, string? Company, int? Workplace, long? SalaryMinMinor, long? SalaryMaxMinor,
    string? SalaryCurrency, int? SalaryPeriod, long? EffectiveAt, string? Locations = null);

/// <summary>Scores postings against a rule set as of a time. A posting it can't score is left out of the result.</summary>
public delegate IReadOnlyList<PostingScore> ScorePostings(RuleSetVersion rules, IReadOnlyList<ScoringCandidate> postings, DateTimeOffset asOf);

/// <summary>Stores postings and remembers seen keys. Writes go through the writer, reads through the reader.</summary>
public sealed class PostingStore(WriterService writer, DatabaseReader reader)
{
    public const int DefaultGraceDays = 60;
    private const long SecondsPerDay = 86_400;

    /// <summary>
    /// Ingests one board's run in a single immediate transaction. A key unseen before is new. One last seen
    /// within <paramref name="graceDays"/> days is the same posting: its last-seen values move at most once a
    /// day, changed fields are updated, and a closed posting reopens. A longer gap is a repost: the posting is
    /// reset with reposted set and viewed_at cleared, and the key keeps its first-seen day and dismissal. Only a complete run closes
    /// this board's open postings that it no longer lists. New and reposted postings store their fields; one seen
    /// again rewrites them only when their hash differs. A new key records its exact first-seen time. With
    /// <paramref name="score"/> and an active rule set, new, reposted and changed postings are then scored as of
    /// <paramref name="now"/> and their scores saved, in the same transaction.
    /// The result names the new and reposted ones that came out Curated and aren't dismissed.
    /// </summary>
    public Task<IngestResult> IngestAsync(
        long sourceId, IReadOnlyList<IncomingPosting> postings, bool complete, DateTimeOffset now, int graceDays = DefaultGraceDays,
        ScorePostings? score = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(postings);
        ArgumentOutOfRangeException.ThrowIfNegative(graceDays);
        var (at, today) = (now.ToUnixTimeSeconds(), now.ToUnixTimeSeconds() / SecondsPerDay);
        return writer.WriteAsync(c =>
        {
            int created = 0, reposted = 0, seen = 0, reopened = 0;
            var (rescore, arrived) = (new List<string>(), new List<string>());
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
                    Db.Execute(c, $"INSERT INTO seen (key, first_seen_day, last_seen_day, first_seen_at) VALUES ({p.SeenKey}, {today}, {today}, {at});");
                    Upsert(c, sourceId, p, at, reposted: false);
                    WriteFields(c, sourceId, p, always: true);
                    rescore.Add(p.SourceJobId);
                    arrived.Add(p.SourceJobId);
                    created++;
                }
                else if (today - lastSeenDay <= graceDays)
                {
                    Db.Execute(c, $"UPDATE seen SET last_seen_day = {today} WHERE key = {p.SeenKey} AND last_seen_day < {today};");
                    var (reopen, changed) = SeenAgain(c, sourceId, p, at, today);
                    reopened += reopen;
                    if ((WriteFields(c, sourceId, p, always: false) | changed) > 0)
                    {
                        rescore.Add(p.SourceJobId);
                    }

                    seen++;
                }
                else
                {
                    Db.Execute(c, $"UPDATE seen SET last_seen_day = {today} WHERE key = {p.SeenKey};");
                    Upsert(c, sourceId, p, at, reposted: true);
                    WriteFields(c, sourceId, p, always: true);
                    rescore.Add(p.SourceJobId);
                    arrived.Add(p.SourceJobId);
                    reposted++;
                }
            }

            var closed = complete
                ? Db.Execute(c, $"""
                    UPDATE posting SET closed_at = {at}
                    WHERE source_id = {sourceId} AND closed_at IS NULL AND source_job_id NOT IN (SELECT value FROM json_each({JsonArray(postings)}));
                    """)
                : 0;
            List<long> newCurated = [];
            if (score is not null && rescore.Count > 0 && ScoreStore.ActiveRuleSet(c) is { } rules)
            {
                var ids = JsonArray(rescore, (json, id) => json.WriteStringValue(id));
                var postingIds = Db.Query(c, $"""
                    SELECT id FROM posting WHERE source_id = {sourceId} AND source_job_id IN (SELECT value FROM json_each({ids})) ORDER BY id;
                    """, r => r.GetInt64(0));
                ScoreStore.SaveScores(c, rules.Version, score(rules, Candidates(c, postingIds), now));
                newCurated = NewCurated(c, sourceId, arrived, rules.Version);
            }

            return new IngestResult(new(created, reposted, seen, closed, reopened), newCurated);
        }, cancellationToken);
    }

    /// <summary>
    /// Scores every stored posting, open or closed, that has no score under the active rule set, as of
    /// <paramref name="asOf"/>, and returns the number of scores written. Each batch is one writer transaction: it reads
    /// the active rule set (with none, the run stops), takes up to <paramref name="batchSize"/> unscored postings after
    /// the last id seen, in id order, scores them and saves the scores. The next batch starts after this batch's last
    /// id, so a posting the scorer leaves out is passed over rather than read again. The run stops after a batch smaller
    /// than <paramref name="batchSize"/>. Cancellation is checked between batches; committed batches stay.
    /// </summary>
    public Task<int> ScoreUnscoredAsync(ScorePostings score, DateTimeOffset asOf, int batchSize = 1000, CancellationToken cancellationToken = default) =>
        ScoreBatchesAsync(score, asOf, batchSize, unscoredOnly: true, cancellationToken);

    /// <summary>
    /// Scores every stored posting, open or closed, under the active rule set as of <paramref name="asOf"/>, replacing
    /// any score it already has, and returns the number of scores written. Batches, order, cancellation and the stop
    /// rule are as in <see cref="ScoreUnscoredAsync"/>, so age-dependent scores can be brought up to date.
    /// </summary>
    public Task<int> ScoreAllAsync(ScorePostings score, DateTimeOffset asOf, int batchSize = 1000, CancellationToken cancellationToken = default) =>
        ScoreBatchesAsync(score, asOf, batchSize, unscoredOnly: false, cancellationToken);

    // The scoring loop both share: keyset by id, one writer transaction per batch, cancellation between batches.
    private async Task<int> ScoreBatchesAsync(ScorePostings score, DateTimeOffset asOf, int batchSize, bool unscoredOnly, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(score);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        var (written, after) = (0, 0L);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var from = after;
            var (read, last, saved) = await writer.WriteAsync(c =>
            {
                if (ScoreStore.ActiveRuleSet(c) is not { } rules)
                {
                    return (0, from, 0);
                }

                var ids = Db.Query(c, $"""
                    SELECT p.id FROM posting p
                    WHERE p.id > {from}
                      AND (NOT {unscoredOnly} OR NOT EXISTS (SELECT 1 FROM posting_score s WHERE s.posting_id = p.id AND s.rule_set_version = {rules.Version}))
                    ORDER BY p.id LIMIT {batchSize};
                    """, r => r.GetInt64(0));
                if (ids.Count == 0)
                {
                    return (0, from, 0);
                }

                var scores = score(rules, Candidates(c, ids), asOf);
                ScoreStore.SaveScores(c, rules.Version, scores);
                return (ids.Count, ids[^1], scores.Count);
            }, cancellationToken).ConfigureAwait(false);
            (written, after) = (written + saved, last);
            if (read < batchSize)
            {
                return written;
            }
        }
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
    /// When each seen key was first seen: its exact time, or the start of its first-seen UTC day for keys first seen
    /// before that time was kept. Keys never seen are left out.
    /// </summary>
    public IReadOnlyDictionary<long, DateTimeOffset> FirstSightings(IReadOnlyCollection<long> seenKeys)
    {
        ArgumentNullException.ThrowIfNull(seenKeys);
        var keys = JsonArray(seenKeys, (json, key) => json.WriteNumberValue(key));
        return reader.Read(c => Db.Query(c, $"""
            SELECT key, coalesce(first_seen_at, first_seen_day * {SecondsPerDay}) FROM seen WHERE key IN (SELECT value FROM json_each({keys}));
            """, r => (Key: r.GetInt64(0), At: DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(1)))))
            .ToDictionary(s => s.Key, s => s.At);
    }

    /// <summary>A posting's stored fields and their hash, or null when there's no such posting.</summary>
    public StoredFields? FieldsOf(long postingId) => reader.Read(c => Fields(c, postingId));

    /// <summary>A posting's stored fields as seen on <paramref name="c"/>, or null when there's no such posting.</summary>
    internal static StoredFields? Fields(SqliteConnection c, long postingId) =>
        Db.Query(c, $"""
            SELECT title_clean, title_key, title_family_key, seniority, seniority_confidence, company, department, locations,
                   workplace, employment_type, salary_min_minor, salary_max_minor, salary_currency, salary_period,
                   posted_at, effective_at, evidence, config_version, extractor_version, fields_hash
            FROM posting WHERE id = {postingId};
            """, r => new StoredFields(
                new PostingFields(
                    Text(r, 0), Text(r, 1), Text(r, 2), Text(r, 3), Int(r, 4), Text(r, 5), Text(r, 6), Text(r, 7), Int(r, 8), Int(r, 9),
                    Long(r, 10), Long(r, 11), Text(r, 12), Int(r, 13), Long(r, 14), Long(r, 15), Blob(r, 16), Text(r, 17), Int(r, 18)),
                Blob(r, 19))).SingleOrDefault();

    /// <summary>
    /// The same posting listed again. A row pruned since is left out; otherwise last_seen_at moves only on a
    /// later day, fields are written only when they differ, and a closed row reopens. Returns 1 if it reopened, and
    /// 1 if its title, URL or description changed.
    /// </summary>
    private static (int Reopened, int Changed) SeenAgain(SqliteConnection c, long sourceId, IncomingPosting p, long at, long today)
    {
        Db.Execute(c, $"""
            UPDATE posting SET last_seen_at = {at}
            WHERE source_id = {sourceId} AND source_job_id = {p.SourceJobId} AND last_seen_at / {SecondsPerDay} < {today};
            """);
        var changed = Db.Execute(c, $"""
            UPDATE posting SET title = {p.Title}, listing_url = {p.ListingUrl}, description_hash = {p.DescriptionHash}
            WHERE source_id = {sourceId} AND source_job_id = {p.SourceJobId}
              AND (title IS NOT {p.Title} OR listing_url IS NOT {p.ListingUrl} OR description_hash IS NOT {p.DescriptionHash});
            """);
        return (Db.Execute(c, $"UPDATE posting SET closed_at = NULL WHERE source_id = {sourceId} AND source_job_id = {p.SourceJobId} AND closed_at IS NOT NULL;"), changed);
    }

    /// <summary>Which of the postings that just arrived the Curated view shows: Curated under these rules and not dismissed.</summary>
    private static List<long> NewCurated(SqliteConnection c, long sourceId, List<string> arrived, long version)
    {
        var ids = JsonArray(arrived, (json, id) => json.WriteStringValue(id));
        return Db.Query(c, $"""
            SELECT p.id FROM posting p
            JOIN posting_score ps ON ps.posting_id = p.id AND ps.rule_set_version = {version}
            LEFT JOIN seen s ON s.key = p.seen_key
            WHERE p.source_id = {sourceId} AND p.source_job_id IN (SELECT value FROM json_each({ids})) AND ps.curated = 1 AND coalesce(s.dismissed, 0) = 0
            ORDER BY p.id;
            """, r => r.GetInt64(0));
    }

    /// <summary>Inserts the posting, or resets an existing row to look first seen now. Pinned is kept.</summary>
    private static void Upsert(SqliteConnection c, long sourceId, IncomingPosting p, long at, bool reposted) =>
        Db.Execute(c, $"""
            INSERT INTO posting (source_id, seen_key, source_job_id, title, listing_url, description_hash, first_seen_at, last_seen_at, reposted)
            VALUES ({sourceId}, {p.SeenKey}, {p.SourceJobId}, {p.Title}, {p.ListingUrl}, {p.DescriptionHash}, {at}, {at}, {reposted})
            ON CONFLICT (source_id, source_job_id) DO UPDATE SET
                seen_key = excluded.seen_key, title = excluded.title, listing_url = excluded.listing_url,
                description_hash = excluded.description_hash, first_seen_at = excluded.first_seen_at,
                last_seen_at = excluded.last_seen_at, closed_at = NULL, reposted = excluded.reposted, viewed_at = NULL;
            """);

    /// <summary>
    /// Writes a posting's fields and their hash; with <paramref name="always"/> false, only when the stored hash
    /// differs. Null fields leave the stored ones as they are. Returns the rows written, 0 or 1.
    /// </summary>
    private static int WriteFields(SqliteConnection c, long sourceId, IncomingPosting p, bool always)
    {
        if (p.Fields is not { } f)
        {
            return 0;
        }

        var hash = f.Hash();
        return Db.Execute(c, $"""
            UPDATE posting SET title_clean = {f.TitleClean}, title_key = {f.TitleKey}, title_family_key = {f.TitleFamilyKey},
                seniority = {f.Seniority}, seniority_confidence = {f.SeniorityConfidence}, company = {f.Company},
                department = {f.Department}, locations = {f.Locations}, workplace = {f.Workplace}, employment_type = {f.EmploymentType},
                salary_min_minor = {f.SalaryMinMinor}, salary_max_minor = {f.SalaryMaxMinor}, salary_currency = {f.SalaryCurrency},
                salary_period = {f.SalaryPeriod}, posted_at = {f.PostedAt}, effective_at = {f.EffectiveAt}, evidence = {f.Evidence},
                config_version = {f.ConfigVersion}, extractor_version = {f.ExtractorVersion}, fields_hash = {hash}
            WHERE source_id = {sourceId} AND source_job_id = {p.SourceJobId} AND ({always} OR fields_hash IS NOT {hash});
            """);
    }

    /// <summary>The postings with these ids, in id order, as scoring reads them.</summary>
    private static List<ScoringCandidate> Candidates(SqliteConnection c, List<long> postingIds)
    {
        var ids = JsonArray(postingIds, (json, id) => json.WriteNumberValue(id));
        return Db.Query(c, $"""
            SELECT p.id, coalesce(p.title_clean, p.title), d.data, p.company, p.workplace, p.salary_min_minor, p.salary_max_minor,
                   p.salary_currency, p.salary_period, p.effective_at, p.locations
            FROM posting p LEFT JOIN description d ON d.hash = p.description_hash
            WHERE p.id IN (SELECT value FROM json_each({ids})) ORDER BY p.id;
            """, r => new ScoringCandidate(r.GetInt64(0), r.GetString(1), Blob(r, 2), Text(r, 3), Int(r, 4), Long(r, 5), Long(r, 6), Text(r, 7), Int(r, 8), Long(r, 9), Text(r, 10)));
    }

    /// <summary>The batch's job ids as one JSON array, so the close query binds a single parameter.</summary>
    private static string JsonArray(IReadOnlyList<IncomingPosting> postings) =>
        JsonArray(postings, (json, p) => json.WriteStringValue(p.SourceJobId));

    private static string JsonArray<T>(IEnumerable<T> items, Action<Utf8JsonWriter, T> write)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();
            foreach (var item in items)
            {
                write(json, item);
            }

            json.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string? Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static int? Int(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt32(i);

    private static long? Long(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);

    private static byte[]? Blob(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : (byte[])r.GetValue(i);

    private static PostingRow Map(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetString(3), r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : (byte[])r.GetValue(6),
        DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(7)), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(8)),
        r.IsDBNull(9) ? null : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(9)), r.GetInt64(10) == 1, r.GetInt64(11) == 1, r.GetInt64(12) == 1);
}
