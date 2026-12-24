using Microsoft.Data.Sqlite;

namespace JobRadar.Data;

/// <summary>The posting lists the app shows.</summary>
public enum PostingView
{
    /// <summary>Every stored posting, newest first.</summary>
    All,

    /// <summary>Postings Curated under the active rule set and not dismissed, best score first.</summary>
    Curated,
}

/// <summary>Where a posting is in triage. When more than one applies, the later one wins: Dismissed over Saved over Seen.</summary>
public enum PostingState
{
    New,
    Seen,
    Saved,
    Dismissed,
}

/// <summary>
/// One row of a posting list. Title is the clean title when there is one. Workplace is the 0004 code and FirstLocation
/// the first place in its locations. Score, Curated and Excluded are under the active rule set, all null when the
/// posting has no score under it or no rule set is active.
/// </summary>
public sealed record PostingListItem(
    long Id, long SeenKey, string Title, string? Company, int? Workplace, string? FirstLocation, DateTimeOffset FirstSeenAt,
    DateTimeOffset? EffectiveAt, bool Closed, bool Reposted, double? Score, bool? Curated, bool? Excluded, PostingState State);

/// <summary>
/// One posting in full. SourceName is the board's display name, or its definition id without one. Description is the
/// stored description, Rules the active rule set, and Score the score under it with its explanation, when there is one.
/// </summary>
public sealed record PostingDetail(
    PostingListItem Item, string ListingUrl, string SourceName, string BoardKey, byte[]? Description, StoredFields Fields, PostingScore? Score, RuleSetVersion? Rules);

/// <summary>A posting's title as scoring reads it, with its company and locations, a JSON array of strings.</summary>
public sealed record PostingTitle(string Title, string? Company = null, string? Locations = null);

/// <summary>
/// Reads postings for the All and Curated views and records which ones were opened. Reads go through the reader,
/// writes through the writer. Save and dismiss are <see cref="PostingStore.SetPinnedAsync"/> and
/// <see cref="PostingStore.SetDismissedAsync"/>.
/// </summary>
public sealed class PostingViewStore(WriterService writer, DatabaseReader reader)
{
    /// <summary>
    /// A view's postings in one query. All lists every stored posting, excluded ones included, by first seen then id,
    /// newest first, and dismissed ones only with <paramref name="includeDismissed"/>. Curated lists postings Curated
    /// under the active rule set and not dismissed, by score, then first seen, then id, highest first.
    /// </summary>
    public IReadOnlyList<PostingListItem> ListPostings(PostingView view, bool includeDismissed = false)
    {
        var curated = view == PostingView.Curated;
        return reader.Read(c => Items(c, curated, includeDismissed && !curated, postingId: null));
    }

    /// <summary>How many postings Curated and All list, without the dismissed ones.</summary>
    public (int Curated, int All) CountPostings() => reader.Read(c => Db.Query(c, $"""
        SELECT coalesce(sum(ps.curated), 0), count(*)
        FROM posting p
        LEFT JOIN seen s ON s.key = p.seen_key
        LEFT JOIN rule_set_version v ON v.active = 1
        LEFT JOIN posting_score ps ON ps.posting_id = p.id AND ps.rule_set_version = v.version
        WHERE coalesce(s.dismissed, 0) = 0;
        """, r => (r.GetInt32(0), r.GetInt32(1))).Single());

    /// <summary>The titles of the postings All lists, without the dismissed ones, in no order.</summary>
    public IReadOnlyList<PostingTitle> ListTitles() => reader.Read(c => Db.Query(c, $"""
        SELECT coalesce(p.title_clean, p.title), p.company, p.locations
        FROM posting p LEFT JOIN seen s ON s.key = p.seen_key
        WHERE coalesce(s.dismissed, 0) = 0;
        """, r => new PostingTitle(r.GetString(0), Text(r, 1), Text(r, 2))));

    /// <summary>One posting with its listing, source, description, fields and score, or null when there's no such posting.</summary>
    public PostingDetail? GetPostingDetail(long id) =>
        reader.Read(c =>
        {
            if (Items(c, curated: false, includeDismissed: true, id) is not [var item] || PostingStore.Fields(c, id) is not { } fields)
            {
                return null;
            }

            var (url, source, board, description) = Db.Query(c, $"""
                SELECT p.listing_url, coalesce(s.display_name, s.definition_id), s.board_key, d.data
                FROM posting p JOIN source s ON s.id = p.source_id LEFT JOIN description d ON d.hash = p.description_hash
                WHERE p.id = {id};
                """, r => (r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : (byte[])r.GetValue(3))).Single();
            var rules = ScoreStore.ActiveRuleSet(c);
            var score = rules is null ? null : ScoreStore.Score(c, id, rules.Version);
            return new PostingDetail(item, url, source, board, description, fields, score, rules);
        });

    /// <summary>Records that a posting was opened, only the first time. Returns whether anything changed.</summary>
    public Task<bool> MarkViewedAsync(long id, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUnixTimeSeconds();
        return writer.WriteAsync(c => Db.Execute(c, $"UPDATE posting SET viewed_at = {at} WHERE id = {id} AND viewed_at IS NULL;") > 0, cancellationToken);
    }

    // The one list query: with postingId set, just that posting whatever the other filters say.
    private static List<PostingListItem> Items(SqliteConnection c, bool curated, bool includeDismissed, long? postingId) =>
        Db.Query(c, $"""
            SELECT p.id, p.seen_key, coalesce(p.title_clean, p.title), p.company, p.workplace,
                   CASE WHEN json_type(p.locations, '$[0]') = 'text' THEN json_extract(p.locations, '$[0]') END,
                   p.first_seen_at, p.effective_at, p.closed_at IS NOT NULL, p.reposted, ps.score, ps.curated, ps.excluded,
                   CASE WHEN coalesce(s.dismissed, 0) = 1 THEN {(int)PostingState.Dismissed}
                        WHEN p.pinned = 1 THEN {(int)PostingState.Saved}
                        WHEN p.viewed_at IS NOT NULL THEN {(int)PostingState.Seen}
                        ELSE {(int)PostingState.New} END
            FROM posting p
            LEFT JOIN seen s ON s.key = p.seen_key
            LEFT JOIN rule_set_version v ON v.active = 1
            LEFT JOIN posting_score ps ON ps.posting_id = p.id AND ps.rule_set_version = v.version
            WHERE CASE WHEN {postingId} IS NOT NULL THEN p.id = {postingId}
                       WHEN {curated} THEN ps.curated = 1 AND coalesce(s.dismissed, 0) = 0
                       ELSE {includeDismissed} OR coalesce(s.dismissed, 0) = 0 END
            ORDER BY CASE WHEN {curated} THEN ps.score END DESC, p.first_seen_at DESC, p.id DESC;
            """, r => new PostingListItem(
                r.GetInt64(0), r.GetInt64(1), r.GetString(2), Text(r, 3), r.IsDBNull(4) ? null : r.GetInt32(4), Text(r, 5),
                DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(6)), r.IsDBNull(7) ? null : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(7)),
                r.GetInt64(8) == 1, r.GetInt64(9) == 1, r.IsDBNull(10) ? null : r.GetDouble(10), Flag(r, 11), Flag(r, 12),
                (PostingState)r.GetInt32(13)));

    private static string? Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static bool? Flag(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i) == 1;
}
