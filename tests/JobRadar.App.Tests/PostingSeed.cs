using System.Globalization;
using System.Text.Json.Nodes;
using JobRadar.App.ViewModels;
using JobRadar.Data;
using JobRadar.Rating;
using JobRadar.Sources.Tests;
using Microsoft.Data.Sqlite;

namespace JobRadar.App.Tests;

/// <summary>A temporary database with the starter rules, seeded with synthetic postings through the stores.</summary>
internal sealed class PostingSeed : IAsyncDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-list-tests-").FullName;
    private readonly Database _database;
    private long _source;
    private long _version;
    private int _jobs;

    private PostingSeed()
    {
        _database = Database.Open(_folder);
        (Postings, Scores, Views) = (
            new PostingStore(_database.Writer, _database.Reader), new ScoreStore(_database.Writer, _database.Reader),
            new PostingViewStore(_database.Writer, _database.Reader));
    }

    public ManualTime Time { get; } = new();

    public PostingStore Postings { get; }

    public ScoreStore Scores { get; }

    public PostingViewStore Views { get; }

    public DateTimeOffset Now => Time.GetUtcNow();

    public PostingData Data => PostingData.From(Views, Postings, Scores);

    public static async Task<PostingSeed> CreateAsync()
    {
        var seed = new PostingSeed();
        seed._source = await new SourceStore(seed._database.Writer, seed._database.Reader).AddSourceAsync("greenhouse", "example-co", null);
        seed._version = await DefaultRuleSet.EnsureInstalledAsync(seed.Scores, seed.Now) ?? 0;
        return seed;
    }

    public async ValueTask DisposeAsync()
    {
        await _database.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>Runs SQL against the database file on a connection of its own, as something outside the app would.</summary>
    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={Path.Join(_folder, "jobradar.db")}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Adds the starter rules with another threshold as a new version and makes it active.</summary>
    public async Task ActivateThresholdAsync(double threshold)
    {
        var rules = JsonNode.Parse(DefaultRuleSet.Document)?.AsObject() ?? [];
        rules["threshold"] = threshold;
        _version = await Scores.AddRuleSetVersionAsync("Stricter", rules.ToJsonString(), Now);
        await Scores.ActivateRuleSetVersionAsync(_version);
    }

    public async Task<long> Add(
        string title, DateTimeOffset at, double? score = null, bool curated = false, bool excluded = false, string company = "Example Co",
        string? location = "Berlin", int workplace = 1, byte[]? explanation = null, string? url = null, byte[]? description = null, string? rules = null)
    {
        if (rules is not null)
        {
            _version = await Scores.AddActiveRuleSetVersionAsync("Mine", rules, Now);
        }

        var n = ++_jobs;
        await Postings.IngestAsync(_source, [Incoming(n, title, at, company, location, workplace, url, description)], false, at);
        var id = Postings.ListBySource(_source).Single(p => p.SourceJobId == n.ToString(CultureInfo.InvariantCulture)).Id;
        if (score is { } value)
        {
            await Scores.SaveScoresAsync(_version, [new(id, value, curated, excluded, value, at, explanation ?? "{}"u8.ToArray())]);
        }

        return id;
    }

    /// <summary>Adds <paramref name="count"/> unscored postings in one ingest.</summary>
    public Task AddMany(int count, DateTimeOffset at)
    {
        var first = _jobs + 1;
        _jobs += count;
        return Postings.IngestAsync(_source, [.. Enumerable.Range(first, count).Select(n => Incoming(n, $"Engineer {n}", at, "Example Co", "Berlin", 1))], false, at);
    }

    private static IncomingPosting Incoming(int n, string title, DateTimeOffset at, string? company, string? location, int workplace, string? url = null, byte[]? description = null)
    {
        var job = n.ToString(CultureInfo.InvariantCulture);
        var locations = location is null ? null : new JsonArray(location).ToJsonString();
        var fields = new PostingFields(
            title, null, null, null, null, company, null, locations, workplace, null, null, null, null, null, null, at.ToUnixTimeSeconds(), null, null, null);
        var hash = description is null ? null : System.Security.Cryptography.SHA256.HashData(description)[..16];
        return new(n, job, title, url ?? $"https://jobs.example.com/{job}", hash, description, fields);
    }
}
