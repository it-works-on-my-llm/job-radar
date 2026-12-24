using System.Text;

namespace JobRadar.Data.Tests;

public sealed class PostingViewStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset _t0 = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] _hash = [.. Enumerable.Range(1, 16).Select(i => (byte)i)];

    private readonly TempDatabase _database = new();
    private readonly WriterService _writer;
    private readonly DatabaseReader _reader;
    private readonly PostingStore _postings;
    private readonly ScoreStore _scores;
    private readonly PostingViewStore _views;
    private long _source;

    public PostingViewStoreTests()
    {
        Migrator.Migrate(_database.Path, _database.BackupsFolder, _t0);
        _writer = new WriterService(_database.Path);
        _reader = new DatabaseReader(_database.Path);
        _postings = new PostingStore(_writer, _reader);
        _scores = new ScoreStore(_writer, _reader);
        _views = new PostingViewStore(_writer, _reader);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _source = await new SourceStore(_writer, _reader).AddSourceAsync("example-ats", "example-co", "Example Co careers", Ct);

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        _database.Dispose();
    }

    [Fact]
    public void A0005DatabaseUpgradesAndKeepsItsData()
    {
        using var old = new TempDatabase();
        new Migrator(MigrationScript.LoadEmbedded().Take(5).ToList()).Apply(old.Path, old.BackupsFolder, _t0);
        using (var c = DbConnections.OpenWriter(old.Path))
        {
            Db.Execute(c, $"INSERT INTO source (definition_id, board_key, created_at) VALUES ({"example-ats"}, {"a"}, {0});");
            Db.Execute(c, $"INSERT INTO rule_set_version (name, document, created_at, active) VALUES ({"Mine"}, {"{}"}, {0}, {1});");
            foreach (var (id, excluded) in new[] { (1L, "true"), (2L, "false") })
            {
                Db.Execute(c, $"""
                    INSERT INTO posting (id, source_id, seen_key, source_job_id, title, listing_url, first_seen_at, last_seen_at)
                    VALUES ({id}, {1}, {id}, {id.ToString(System.Globalization.CultureInfo.InvariantCulture)}, {"Widget Engineer"}, {"https://jobs.example.com/"}, {0}, {0});
                    """);
                var explanation = Encoding.UTF8.GetBytes($$"""{"format":1,"score":40,"excluded":{{excluded}}}""");
                Db.Execute(c, $"""
                    INSERT INTO posting_score (posting_id, rule_set_version, score, curated, static_points, scored_at, explanation)
                    VALUES ({id}, {1}, {40.0}, {0}, {40.0}, {0}, {explanation});
                    """);
            }
        }

        Migrator.Migrate(old.Path, old.BackupsFolder, _t0.AddMinutes(1));

        using var upgraded = DbConnections.OpenWriter(old.Path);
        Assert.Equal(MigrationScript.LoadEmbedded().Count, Db.ScalarInt64(upgraded, $"PRAGMA user_version;"));
        Assert.Equal(2, Db.ScalarInt64(upgraded, $"SELECT count(*) FROM posting WHERE title = {"Widget Engineer"} AND viewed_at IS NULL;"));
        Assert.Equal(
            [(1L, 1L), (2L, 0L)],
            Db.Query(upgraded, $"SELECT posting_id, excluded FROM posting_score ORDER BY posting_id;", r => (r.GetInt64(0), r.GetInt64(1))));
    }

    [Fact]
    public async Task EachStateWithDismissedOverSavedOverSeen()
    {
        var (fresh, viewed, saved, savedViewed, dismissedSaved) =
            (await Add("1", _t0), await Add("2", _t0), await Add("3", _t0), await Add("4", _t0), await Add("5", _t0));
        await _views.MarkViewedAsync(viewed, _t0, Ct);
        await _views.MarkViewedAsync(savedViewed, _t0, Ct);
        foreach (var id in new[] { saved, savedViewed, dismissedSaved })
        {
            await _postings.SetPinnedAsync(id, true, Ct);
        }

        await _postings.SetDismissedAsync(SeenKey(dismissedSaved), true, Ct);

        var states = _views.ListPostings(PostingView.All, includeDismissed: true).ToDictionary(p => p.Id, p => p.State);
        Assert.Equal(PostingState.New, states[fresh]);
        Assert.Equal(PostingState.Seen, states[viewed]);
        Assert.Equal(PostingState.Saved, states[saved]);
        Assert.Equal(PostingState.Saved, states[savedViewed]);
        Assert.Equal(PostingState.Dismissed, states[dismissedSaved]);
    }

    [Fact]
    public async Task ARepostIsNewAgain()
    {
        var id = await Add("1", _t0);
        await _views.MarkViewedAsync(id, _t0, Ct);
        Assert.Equal(PostingState.Seen, Assert.Single(_views.ListPostings(PostingView.All)).State);

        await Add("1", _t0.AddDays(PostingStore.DefaultGraceDays + 1));

        var reposted = Assert.Single(_views.ListPostings(PostingView.All));
        Assert.Equal((id, true, PostingState.New), (reposted.Id, reposted.Reposted, reposted.State));
    }

    [Fact]
    public async Task TheCountsAreOfWhatTheListsShow()
    {
        Assert.Equal((0, 0), _views.CountPostings());
        var (curated, uncurated, dismissed) = (await Add("1", _t0), await Add("2", _t0), await Add("3", _t0));
        await Add("4", _t0);
        Assert.Equal((0, 4), _views.CountPostings());

        await _scores.SaveScoresAsync(await ActiveVersion(), [Score(curated, 80), Score(uncurated, 20, curated: false), Score(dismissed, 90)], Ct);
        await _postings.SetDismissedAsync(SeenKey(dismissed), true, Ct);

        Assert.Equal((1, 3), _views.CountPostings());
        Assert.Equal((1, 3), (_views.ListPostings(PostingView.Curated).Count, _views.ListPostings(PostingView.All).Count));

        // Another rule set's scores don't count.
        await ActiveVersion();
        Assert.Equal((0, 3), _views.CountPostings());
    }

    [Fact]
    public async Task TheTitlesAreThoseOfEveryPostingThatIsntDismissed()
    {
        Assert.Empty(_views.ListTitles());
        await Add("1", _t0);
        var dismissed = await Add("2", _t0);
        await _postings.SetDismissedAsync(SeenKey(dismissed), true, Ct);

        var shown = Assert.Single(_views.ListPostings(PostingView.All));
        var title = Assert.Single(_views.ListTitles());
        Assert.Equal((shown.Title, shown.Company), (title.Title, title.Company));
        Assert.Equal(shown.FirstLocation is null, title.Locations is null);
    }

    [Fact]
    public async Task CuratedHasOnlyCuratedUndismissedScoredPostingsBestFirst()
    {
        var (good, best, uncurated, dismissed, unscored) =
            (await Add("1", _t0), await Add("2", _t0), await Add("3", _t0), await Add("4", _t0), await Add("5", _t0));
        var version = await ActiveVersion();
        await _scores.SaveScoresAsync(version, [Score(good, 80), Score(best, 90), Score(uncurated, 50, curated: false), Score(dismissed, 95)], Ct);
        await _postings.SetDismissedAsync(SeenKey(dismissed), true, Ct);

        Assert.Equal([best, good], _views.ListPostings(PostingView.Curated).Select(p => p.Id));
        Assert.DoesNotContain(unscored, _views.ListPostings(PostingView.Curated, includeDismissed: true).Select(p => p.Id));
    }

    [Fact]
    public async Task AllListsNewestFirstWithExcludedAndDismissedOnlyWhenAsked()
    {
        var (older, excluded, dismissed) = (await Add("1", _t0), await Add("2", _t0.AddHours(1)), await Add("3", _t0.AddHours(2)));
        var sameTime = await Add("4", _t0.AddHours(1));
        await _scores.SaveScoresAsync(await ActiveVersion(), [Score(excluded, 0, curated: false, excluded: true)], Ct);
        await _postings.SetDismissedAsync(SeenKey(dismissed), true, Ct);

        Assert.Equal([sameTime, excluded, older], _views.ListPostings(PostingView.All).Select(p => p.Id));
        Assert.Equal([dismissed, sameTime, excluded, older], _views.ListPostings(PostingView.All, includeDismissed: true).Select(p => p.Id));
        var item = _views.ListPostings(PostingView.All).Single(p => p.Id == excluded);
        Assert.Equal<(double?, bool?, bool?)>((0, false, true), (item.Score, item.Curated, item.Excluded));
    }

    [Fact]
    public async Task ScoresComeFromTheActiveVersionOnly()
    {
        var (first, second) = (await Add("1", _t0), await Add("2", _t0));
        Assert.All(_views.ListPostings(PostingView.All), p => Assert.True(p is { Score: null, Curated: null, Excluded: null }));
        var old = await ActiveVersion();
        await _scores.SaveScoresAsync(old, [Score(first, 70), Score(second, 60)], Ct);
        var current = await _scores.AddRuleSetVersionAsync("Next", "{}", _t0, Ct);
        await _scores.SaveScoresAsync(current, [Score(second, 30, curated: false)], Ct);

        await _scores.ActivateRuleSetVersionAsync(current, Ct);

        var all = _views.ListPostings(PostingView.All).ToDictionary(p => p.Id);
        Assert.Equal(2, all.Count);
        Assert.True(all[first] is { Score: null, Curated: null, Excluded: null });
        Assert.Equal<(double?, bool?)>((30, false), (all[second].Score, all[second].Curated));
        Assert.Empty(_views.ListPostings(PostingView.Curated));
        Assert.Equal(30, _views.GetPostingDetail(second)?.Score?.Score);
    }

    [Fact]
    public async Task DetailBringsTheListingDescriptionFieldsAndExplanation()
    {
        var id = await Add("1", _t0, locations: """["Berlin", "Remote"]""");
        await _scores.SaveScoresAsync(await ActiveVersion(), [Score(id, 75)], Ct);

        var detail = _views.GetPostingDetail(id);

        Assert.NotNull(detail);
        Assert.Equal(("Widget Engineer", "Example Co", "Berlin"), (detail.Item.Title, detail.Item.Company, detail.Item.FirstLocation));
        Assert.Equal(("https://jobs.example.com/1", "Example Co careers", "example-co"), (detail.ListingUrl, detail.SourceName, detail.BoardKey));
        Assert.Equal("description 1"u8.ToArray(), detail.Description);
        Assert.Equivalent(_postings.FieldsOf(id), detail.Fields, strict: true);
        Assert.Equal(Score(id, 75).Explanation, detail.Score?.Explanation);
        Assert.Null(_views.GetPostingDetail(id + 100));
    }

    [Fact]
    public async Task MarkingViewedTwiceKeepsTheFirstTime()
    {
        var id = await Add("1", _t0);

        Assert.True(await _views.MarkViewedAsync(id, _t0.AddHours(1), Ct));
        Assert.False(await _views.MarkViewedAsync(id, _t0.AddHours(2), Ct));

        Assert.Equal(_t0.AddHours(1).ToUnixTimeSeconds(), _reader.Read(c => Db.ScalarInt64(c, $"SELECT viewed_at FROM posting WHERE id = {id};")));
    }

    [Fact]
    public async Task FirstLocationAndTitleFallBack()
    {
        var (many, none) = (await Add("1", _t0, locations: """["Paris", "Lyon", "Remote"]"""), await Add("2", _t0, locations: null, clean: false));

        var items = _views.ListPostings(PostingView.All).ToDictionary(p => p.Id);

        Assert.Equal(("Paris", "Widget Engineer"), (items[many].FirstLocation, items[many].Title));
        Assert.Equal((null, "Widget Engineer (m/f/d)"), (items[none].FirstLocation, items[none].Title));
    }

    private static PostingScore Score(long id, double score, bool curated = true, bool excluded = false) =>
        new(id, score, curated, excluded, score, _t0, Encoding.UTF8.GetBytes($$"""{"format":1,"posting":{{id}}}"""));

    private async Task<long> Add(string jobId, DateTimeOffset at, string? locations = """["Berlin"]""", bool clean = true)
    {
        var fields = new PostingFields(
            clean ? "Widget Engineer" : null, null, null, null, null, "Example Co", null, locations, 1, null, null, null, null, null, null,
            at.ToUnixTimeSeconds(), null, null, null);
        byte[] hash = [.. _hash[..15], byte.Parse(jobId, System.Globalization.CultureInfo.InvariantCulture)];
        await _postings.IngestAsync(
            _source,
            [new(long.Parse(jobId, System.Globalization.CultureInfo.InvariantCulture), jobId, "Widget Engineer (m/f/d)", $"https://jobs.example.com/{jobId}",
                hash, Encoding.UTF8.GetBytes($"description {jobId}"), fields)],
            false, at, cancellationToken: Ct);
        return _postings.ListBySource(_source).Single(p => p.SourceJobId == jobId).Id;
    }

    private long SeenKey(long id) => _postings.ListBySource(_source).Single(p => p.Id == id).SeenKey;

    private async Task<long> ActiveVersion()
    {
        var version = await _scores.AddRuleSetVersionAsync("Mine", "{}", _t0, Ct);
        await _scores.ActivateRuleSetVersionAsync(version, Ct);
        return version;
    }
}
