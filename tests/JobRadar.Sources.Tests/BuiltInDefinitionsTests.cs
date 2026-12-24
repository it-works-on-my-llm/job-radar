using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using JobRadar.Sources.Http;
using JobRadar.Sources.Transforms;

namespace JobRadar.Sources.Tests;

/// <summary>The shipped definitions against synthetic fixtures that mirror each API's structure.</summary>
public sealed class BuiltInDefinitionsTests
{
    [Fact]
    public void LoadReturnsExactlyTheShippedDefinitions()
    {
        var definitions = BuiltInDefinitions.Load();

        Assert.Equal(["ashby", "greenhouse", "lever", "lever-eu"], definitions.Keys.Order(StringComparer.Ordinal));
        Assert.All(definitions, d => Assert.Empty(DefinitionValidator.Validate(d.Value.Definition)));
    }

    [Theory]
    [InlineData("other.json", "{GREENHOUSE}", "Built-in definition other.json must be named greenhouse.json.")]
    [InlineData("broken.json", "{}", "Built-in definition broken.json isn't valid: /formatVersion: Only format version 1 is supported.")]
    public void BadFilesThrowNamingTheFile(string file, string content, string message)
    {
        var json = content == "{GREENHOUSE}" ? Resource("greenhouse.json") : content;

        var error = Assert.Throws<InvalidOperationException>(() => BuiltInDefinitions.Load([(file, () => Open(json))]));

        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADuplicateIdThrows()
    {
        var json = Resource("ashby.json");

        var error = Assert.Throws<InvalidOperationException>(() => BuiltInDefinitions.Load([("ashby.json", () => Open(json)), ("ashby.json", () => Open(json))]));

        Assert.Equal("Built-in definition ashby.json repeats the id ashby.", error.Message);
    }

    [Fact]
    public async Task GreenhouseMapsEveryField()
    {
        var (run, url) = await Fetch("greenhouse", "https://boards-api.greenhouse.io/v1/boards/example-co/jobs?content=true", "greenhouse-jobs.json");

        Assert.Equal("https://boards-api.greenhouse.io/v1/boards/example-co/jobs?content=true", url);
        Assert.Equal((true, StopReason.SinglePage, 1, 0), (run.Complete, run.StopReason, run.Pages, run.Skipped));
        Assert.Equal(
            [
                """
                sourceJobId=4012345678
                title=Senior Widget Engineer
                listingUrl=https://jobs.example.com/example-co/jobs/4012345678
                requisitionId=REQ-1001
                company=Example Co
                department=Engineering, Platform
                location=Springfield, Example State
                postedAt=2026-11-02T14:15:00.000Z
                updatedAt=2026-11-20T21:30:00.000Z
                descriptionHtml=<p>Lorem ipsum &amp; dolor.</p><ul><li>Sit amet</li></ul>
                """,
                """
                sourceJobId=4012345679
                title=Account Lorem
                listingUrl=https://jobs.example.com/example-co/jobs/4012345679
                requisitionId=REQ-1002
                company=Example Co
                department=Sales
                location=Remote
                postedAt=2026-10-15T12:00:00.000Z
                updatedAt=2026-10-16T12:00:00.000Z
                descriptionHtml=<p>Consectetur adipiscing.</p>
                """,
                """
                sourceJobId=4012345680
                title=Ipsum Analyst
                listingUrl=https://jobs.example.com/example-co/jobs/4012345680
                requisitionId=REQ-1003
                company=Example Co
                department=(null)
                location=Shelbyville
                postedAt=2026-12-01T08:00:00.000Z
                updatedAt=2026-12-01T08:00:00.000Z
                descriptionHtml=Plain lorem text
                """,
            ],
            run.Postings.Select(Show));
    }

    [Fact]
    public async Task AshbyMapsEveryField()
    {
        var (run, url) = await Fetch("ashby", "https://api.ashbyhq.com/posting-api/job-board/example-co?includeCompensation=true", "ashby-job-board.json");

        Assert.Equal("https://api.ashbyhq.com/posting-api/job-board/example-co?includeCompensation=true", url);
        Assert.Equal((true, StopReason.SinglePage, 1, 0), (run.Complete, run.StopReason, run.Pages, run.Skipped));
        Assert.Equal(
            [
                """
                sourceJobId=3f2a9c1e-7b4d-4e8a-9c3f-1a2b3c4d5e6f
                title=Lorem Ipsum Designer
                listingUrl=https://jobs.example.com/example-co/3f2a9c1e-7b4d-4e8a-9c3f-1a2b3c4d5e6f
                applyUrl=https://jobs.example.com/example-co/3f2a9c1e-7b4d-4e8a-9c3f-1a2b3c4d5e6f/application
                department=Design
                location=Remote - Example Region\nSpringfield
                workplaceType=Remote
                employmentType=FullTime
                postedAt=2026-11-20T16:45:12.345Z
                descriptionHtml=<p>Dolor sit amet.</p>
                salaryText=$100K - $120K
                """,
                """
                sourceJobId=7c8d9e0f-1a2b-4c3d-8e4f-5a6b7c8d9e0f
                title=Dolor Coordinator
                listingUrl=https://jobs.example.com/example-co/7c8d9e0f-1a2b-4c3d-8e4f-5a6b7c8d9e0f
                applyUrl=https://jobs.example.com/example-co/7c8d9e0f-1a2b-4c3d-8e4f-5a6b7c8d9e0f/application
                department=Operations
                location=Shelbyville
                workplaceType=Hybrid
                employmentType=PartTime
                postedAt=2026-10-01T00:00:00.000Z
                descriptionHtml=<p>Adipiscing elit.</p><ul><li>Sed do</li></ul>
                salaryText=EUR 40K - 50K
                """,
                """
                sourceJobId=a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d
                title=Tempor Technician
                listingUrl=https://jobs.example.com/example-co/a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d
                applyUrl=https://jobs.example.com/example-co/a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d/application
                department=Field
                location=Ogdenville
                workplaceType=OnSite
                employmentType=Contract
                postedAt=2026-12-05T03:00:00.500Z
                descriptionHtml=<p>Incididunt ut labore.</p>
                salaryText=(null)
                """,
            ],
            run.Postings.Select(Show));
    }

    [Fact]
    public async Task LeverPagesUntilEmptyAndMapsEveryField()
    {
        const string Page1 = "https://api.lever.co/v0/postings/example-co?mode=json&skip=0&limit=100";
        const string Page2 = "https://api.lever.co/v0/postings/example-co?mode=json&skip=100&limit=100";

        var (run, urls) = await FetchPages("lever", (Page1, Fixture("lever-postings.json")), (Page2, "[]"));

        Assert.Equal([Page1, Page2], urls);
        Assert.Equal((true, StopReason.EmptyPage, 2, 0), (run.Complete, run.StopReason, run.Pages, run.Skipped));
        Assert.Equal(
            [
                """
                sourceJobId=5d6e7f80-1a2b-4c3d-9e8f-0a1b2c3d4e5f
                title=Lorem Platform Engineer
                listingUrl=https://jobs.example.com/example-co/5d6e7f80-1a2b-4c3d-9e8f-0a1b2c3d4e5f
                applyUrl=https://jobs.example.com/example-co/5d6e7f80-1a2b-4c3d-9e8f-0a1b2c3d4e5f/apply
                department=Engineering
                location=Springfield\nSpringfield\nRemote
                workplaceType=hybrid
                employmentType=Full-time
                postedAt=2025-11-24T12:00:00.000Z
                descriptionHtml=<div>Lorem ipsum.</div>\nRequirements\n<li>Dolor</li><li>Sit</li>\nBenefits\n<li>Amet</li>\n
                salaryMin=90000
                salaryMax=110000
                salaryCurrency=USD
                salaryPeriod=per-year-salary
                """,
                """
                sourceJobId=6e7f8091-2b3c-4d5e-8f90-1b2c3d4e5f60
                title=Ipsum Support Specialist
                listingUrl=https://jobs.example.com/example-co/6e7f8091-2b3c-4d5e-8f90-1b2c3d4e5f60
                applyUrl=https://jobs.example.com/example-co/6e7f8091-2b3c-4d5e-8f90-1b2c3d4e5f60/apply
                department=Support
                location=Remote\nRemote
                workplaceType=remote
                employmentType=(null)
                postedAt=2025-10-24T14:00:00.500Z
                descriptionHtml=<p>Consectetur.</p>\n<div>Closing lorem.</div>
                salaryMin=(null)
                salaryMax=(null)
                salaryCurrency=(null)
                salaryPeriod=(null)
                """,
                """
                sourceJobId=7f8091a2-3c4d-4e5f-9a01-2c3d4e5f6071
                title=Dolor Account Lead
                listingUrl=https://jobs.example.com/example-co/7f8091a2-3c4d-4e5f-9a01-2c3d4e5f6071
                applyUrl=https://jobs.example.com/example-co/7f8091a2-3c4d-4e5f-9a01-2c3d4e5f6071/apply
                department=Sales
                location=Shelbyville\nShelbyville
                workplaceType=onsite
                employmentType=Part-time
                postedAt=2025-12-03T22:15:00.000Z
                descriptionHtml=\nDuties\n<li>Tempor</li>\n
                salaryMin=(null)
                salaryMax=(null)
                salaryCurrency=(null)
                salaryPeriod=(null)
                """,
            ],
            run.Postings.Select(Show));
    }

    [Fact]
    public async Task LeverEuUsesTheEuHost()
    {
        const string Page1 = "https://api.eu.lever.co/v0/postings/example-co?mode=json&skip=0&limit=100";

        var (run, urls) = await FetchPages("lever-eu", (Page1, "[]"));

        Assert.Equal([Page1], urls);
        Assert.Equal((true, StopReason.EmptyPage), (run.Complete, run.StopReason));
    }

    [Theory]
    [InlineData("""{ "location": "Springfield" }""", "Springfield")]
    [InlineData("""{ "location": "Springfield", "allLocations": null }""", "Springfield")]
    [InlineData("""{ "location": "Springfield", "allLocations": [] }""", "Springfield")]
    [InlineData("""{ "location": "Springfield", "allLocations": [null, "Shelbyville", 7] }""", "Springfield\nShelbyville\n7")]
    [InlineData("""{ "allLocations": ["Springfield", "Shelbyville"] }""", "Springfield\nShelbyville")]
    [InlineData("""{ "location": null, "allLocations": ["Springfield"] }""", "Springfield")]
    [InlineData("{}", null)]
    [InlineData("null", null)]
    public void LeverReadsEveryLocation(string categories, string? location)
    {
        var posting = $$"""[{ "id": "1", "text": "Baker", "hostedUrl": "https://jobs.example.com/1", "categories": {{categories}} }]""";
        Assert.All(["lever", "lever-eu"], id => Assert.Equal(location, Location(id, posting)));
    }

    [Theory]
    [InlineData("""
        "location": "Springfield"
        """, "Springfield")]
    [InlineData("""
        "location": "Springfield", "secondaryLocations": null
        """, "Springfield")]
    [InlineData("""
        "location": "Springfield", "secondaryLocations": []
        """, "Springfield")]
    [InlineData("""
        "location": "Springfield", "secondaryLocations": [{ "location": null }, {}, { "location": "Shelbyville" }, null]
        """, "Springfield\nShelbyville")]
    [InlineData("""
        "location": null, "secondaryLocations": [{ "location": "Shelbyville" }]
        """, "Shelbyville")]
    [InlineData("""
        "department": "Kitchen"
        """, null)]
    public void AshbyReadsEveryLocation(string fields, string? location) =>
        Assert.Equal(location, Location("ashby", $$"""{ "jobs": [{ "id": "1", "title": "Baker", "jobUrl": "https://jobs.example.com/1", {{fields}} }] }"""));

    private static string? Location(string id, string json)
    {
        using var document = JsonDocument.Parse(json);
        var posting = Assert.Single(RecordMapper.Map(BuiltInDefinitions.Load()[id], document.RootElement, new(new Uri("https://jobs.example.com/"))).Records);
        return (posting.Fields[FieldTarget.Location].Value as TextValue)?.Text;
    }

    private static async Task<(ListRun Run, string Url)> Fetch(string id, string url, string fixture)
    {
        var (run, urls) = await FetchPages(id, (url, Fixture(fixture)));
        return (run, Assert.Single(urls));
    }

    private static async Task<(ListRun Run, IReadOnlyList<string> Urls)> FetchPages(string id, params (string Url, string Body)[] pages)
    {
        var stub = new StubHandler();
        foreach (var (url, body) in pages)
        {
            stub.On(url, _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }

        using var fetcher = new HttpFetcher(stub);
        var run = await ListFetcher.FetchAsync(BuiltInDefinitions.Load()[id], "example-co", fetcher, null, TestContext.Current.CancellationToken);
        return (run, [.. stub.Requests.Select(r => r.Url)]);
    }

    private static string Fixture(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file));

    private static string Show(MappedPosting posting) => string.Join('\n', posting.Fields.OrderBy(f => f.Key).Select(f =>
        $"{char.ToLowerInvariant(f.Key.ToString()[0])}{f.Key.ToString()[1..]}=" + f.Value.Value switch
        {
            TextValue t => t.Text.Replace("\n", "\\n", StringComparison.Ordinal),
            NumberValue n => n.Number.ToString(CultureInfo.InvariantCulture),
            DateValue d => d.Date.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            NullValue => "(null)",
            var other => $"unexpected {other}",
        }));

    private static string Resource(string file)
    {
        using var stream = typeof(BuiltInDefinitions).Assembly.GetManifestResourceStream($"JobRadar.Sources.Definitions.{file}")
            ?? throw new InvalidOperationException($"No resource {file}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static MemoryStream Open(string json) => new(Encoding.UTF8.GetBytes(json));
}
