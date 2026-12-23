using Microsoft.Data.Sqlite;

namespace JobRadar.Data;

/// <summary>An installed rule set: its version number, name and canonical JSON document.</summary>
public sealed record RuleSetVersion(long Version, string Name, string Document);

/// <summary>
/// A posting's score under one rule-set version. Excluded is true when a knock-out excluded it; StaticPoints is the sum
/// of the points that don't depend on time; ScoredAt is the time the score is as of; Explanation is the scorer's
/// encoded result.
/// </summary>
public sealed record PostingScore(
    long PostingId, double Score, bool Curated, bool Excluded, double StaticPoints, DateTimeOffset ScoredAt, byte[] Explanation);

/// <summary>
/// Stores rule-set versions and posting scores (migration 0005). Writes go through the writer, each in its own
/// immediate transaction; reads go through the reader.
/// </summary>
public sealed class ScoreStore(WriterService writer, DatabaseReader reader)
{
    public const int DefaultDeleteBatchSize = 5000;

    /// <summary>Adds a rule set as a new, inactive version and returns its version number.</summary>
    public Task<long> AddRuleSetVersionAsync(string name, string document, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(document);
        var at = now.ToUnixTimeSeconds();
        return writer.WriteAsync(
            c => Db.ScalarInt64(c, $"INSERT INTO rule_set_version (name, document, created_at) VALUES ({name}, {document}, {at}) RETURNING version;")
                ?? throw new InvalidOperationException("INSERT ... RETURNING gave no version."),
            cancellationToken);
    }

    /// <summary>
    /// Adds a rule set as the active version only if no version exists at all, active or not, in one statement so two
    /// callers can't both add one. Returns the new version, or null when there already was one.
    /// </summary>
    public Task<long?> AddFirstRuleSetVersionAsync(string name, string document, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(document);
        var at = now.ToUnixTimeSeconds();
        return writer.WriteAsync(
            c => Db.ScalarInt64(c, $"""
                INSERT INTO rule_set_version (name, document, created_at, active)
                SELECT {name}, {document}, {at}, 1 WHERE NOT EXISTS (SELECT 1 FROM rule_set_version) RETURNING version;
                """),
            cancellationToken);
    }

    /// <summary>
    /// Adds a rule set as a new version and makes it the only active one, in one transaction, so readers see the old
    /// active version or the new one. Returns its version number.
    /// </summary>
    public Task<long> AddActiveRuleSetVersionAsync(string name, string document, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(document);
        var at = now.ToUnixTimeSeconds();
        return writer.WriteAsync(c =>
        {
            Db.Execute(c, $"UPDATE rule_set_version SET active = 0 WHERE active = 1;");
            return Db.ScalarInt64(c, $"INSERT INTO rule_set_version (name, document, created_at, active) VALUES ({name}, {document}, {at}, 1) RETURNING version;")
                ?? throw new InvalidOperationException("INSERT ... RETURNING gave no version.");
        }, cancellationToken);
    }

    /// <summary>
    /// Makes <paramref name="version"/> the active rule set: one transaction clears the old active flag and sets the
    /// new one, so readers see one active version or the other. An unknown version changes nothing and throws.
    /// </summary>
    public Task ActivateRuleSetVersionAsync(long version, CancellationToken cancellationToken = default) =>
        writer.WriteAsync(c =>
        {
            Db.Execute(c, $"UPDATE rule_set_version SET active = 0 WHERE active = 1 AND version <> {version};");
            if (Db.Execute(c, $"UPDATE rule_set_version SET active = 1 WHERE version = {version};") == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(version), version, "There's no rule set with this version.");
            }
        }, cancellationToken);

    /// <summary>The active rule set, or null when none is active.</summary>
    public RuleSetVersion? GetActiveRuleSet() => reader.Read(ActiveRuleSet);

    /// <summary>Saves scores under <paramref name="version"/> in one transaction, replacing a posting's earlier score for it.</summary>
    public Task SaveScoresAsync(long version, IReadOnlyList<PostingScore> scores, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scores);
        return writer.WriteAsync(c => SaveScores(c, version, scores), cancellationToken);
    }

    /// <summary>
    /// Deletes the scores of every version except the active one and returns how many. Each batch of at most
    /// <paramref name="batchSize"/> is one transaction that reads the active version itself, so a version activated
    /// meanwhile keeps its scores. With no active version nothing is deleted. Cancellation is checked between batches.
    /// </summary>
    public async Task<int> DeleteOldScoresAsync(int batchSize = DefaultDeleteBatchSize, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        var (total, deleted) = (0, 0);
        do
        {
            // Two ranges rather than <>, so the version index finds the rows without reading the active version's.
            deleted = await writer.WriteAsync(c => ActiveRuleSet(c) is not { Version: var active } ? 0 : Db.Execute(c, $"""
                DELETE FROM posting_score WHERE rowid IN (
                    SELECT rowid FROM posting_score WHERE rule_set_version < {active} OR rule_set_version > {active} LIMIT {batchSize});
                """), cancellationToken).ConfigureAwait(false);
            total += deleted;
        }
        while (deleted >= batchSize);

        return total;
    }

    /// <summary>A posting's score under <paramref name="version"/>, or null when it has none.</summary>
    public PostingScore? GetScore(long postingId, long version) => reader.Read(c => Score(c, postingId, version));

    /// <summary>A posting's score under <paramref name="version"/> as seen on <paramref name="c"/>, or null.</summary>
    internal static PostingScore? Score(SqliteConnection c, long postingId, long version) =>
        Db.Query(c, $"""
            SELECT posting_id, score, curated, excluded, static_points, scored_at, explanation
            FROM posting_score WHERE posting_id = {postingId} AND rule_set_version = {version};
            """, r => new PostingScore(
                r.GetInt64(0), r.GetDouble(1), r.GetInt64(2) == 1, r.GetInt64(3) == 1, r.GetDouble(4),
                DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(5)), (byte[])r.GetValue(6)))
            .SingleOrDefault();

    /// <summary>The active rule set as seen on <paramref name="c"/>, for use inside another transaction.</summary>
    internal static RuleSetVersion? ActiveRuleSet(SqliteConnection c) =>
        Db.Query(c, $"SELECT version, name, document FROM rule_set_version WHERE active = 1;", r => new RuleSetVersion(r.GetInt64(0), r.GetString(1), r.GetString(2)))
            .SingleOrDefault();

    /// <summary>Upserts scores on <paramref name="c"/>; the caller's transaction makes the batch all or nothing.</summary>
    internal static void SaveScores(SqliteConnection c, long version, IReadOnlyList<PostingScore> scores)
    {
        foreach (var s in scores)
        {
            var scoredAt = s.ScoredAt.ToUnixTimeSeconds();
            Db.Execute(c, $"""
                INSERT INTO posting_score (posting_id, rule_set_version, score, curated, excluded, static_points, scored_at, explanation)
                VALUES ({s.PostingId}, {version}, {s.Score}, {s.Curated}, {s.Excluded}, {s.StaticPoints}, {scoredAt}, {s.Explanation})
                ON CONFLICT (posting_id, rule_set_version) DO UPDATE SET
                    score = excluded.score, curated = excluded.curated, excluded = excluded.excluded, static_points = excluded.static_points,
                    scored_at = excluded.scored_at, explanation = excluded.explanation;
                """);
        }
    }
}
