using System.Text.Json;
using JobRadar.Data;
using JobRadar.Extraction;
using JobRadar.Extraction.Dates;
using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Structured;
using JobRadar.Extraction.Text;
using JobRadar.Extraction.Titles;
using JobRadar.Rating;
using JobRadar.Sources;
using JobRadar.Sources.RichText;
using JobRadar.Sources.Transforms;
using Microsoft.Data.Sqlite;

// Runs the sources engine, the built-in definitions, the sanitizer, the description codec, plain-text flattening,
// text normalization and tokenizing, the English language pack, title cleaning, keys and matching, and
// structured value mappings and fields, and rule-set loading, validation, compiling, matching and scoring, profiles, and
// migrations, score storage and the embedded starter rules, under Native AOT.
try
{
    var definitions = BuiltInDefinitions.Load();
    Check(definitions.Count >= 4 && definitions.ContainsKey("greenhouse"), $"built-in definitions: {string.Join(", ", definitions.Keys)}");

    // Synthetic, in the shape of a Greenhouse list response.
    using var response = JsonDocument.Parse("""
        { "jobs": [{ "id": 4012345678, "title": " Widget Engineer ", "absolute_url": "https://jobs.example.com/example-co/jobs/4012345678",
          "departments": [{ "name": "Engineering" }], "first_published": "2026-11-02T09:15:00-05:00",
          "content": "&lt;p&gt;Lorem &amp;amp; ipsum&lt;/p&gt;" }], "meta": { "total": 1 } }
        """);
    var mapped = RecordMapper.Map(definitions["greenhouse"], response.RootElement, new(new Uri("https://boards-api.greenhouse.io/v1/boards/example-co/jobs")));
    var posting = mapped.Records is [var one] ? one : throw new InvalidOperationException($"mapped {mapped.Records.Count} records");
    Check(posting is { SourceJobId: "4012345678", Title: "Widget Engineer" }, "id and title");
    Check(posting.Fields[FieldTarget.PostedAt].Value is DateValue { Date.Hour: 14 }, "posted date in UTC");
    var html = posting.Fields[FieldTarget.DescriptionHtml].Value is TextValue t ? t.Text : "";
    Check(html == "<p>Lorem &amp; ipsum</p>", "decoded description");

    var (document, report) = HtmlSanitizer.Sanitize(
        """<div><div><p onclick="steal()">Hi <a href="javascript:alert(1)">there</a>, jobs@example.com<script>alert(1)</script></p></div></div><a href="/apply">Apply</a>""",
        new Uri("https://jobs.example.com/example-co/"));
    Check(report is { DroppedElements: 1, ContactsRemoved: 1, Truncated: false }, "sanitize report");
    Check(document.Blocks is [Paragraph { Inlines: [Text { Value: "Hi there, [email removed]" }] }, Paragraph { Inlines: [Link { Inlines: [Text { Value: "Apply" }] } link] }]
        && link.Href.AbsoluteUri == "https://jobs.example.com/apply", "sanitized tree");

    var stored = RichDocumentCodec.Encode(document);
    Check(stored[0] == RichDocumentCodec.BrotliCodec && RichDocumentCodec.TryDecode(stored, out var copy)
        && copy.Blocks is [Paragraph { Inlines: [Text { Value: "Hi there, [email removed]" }] }, Paragraph { Inlines: [Link { Href.AbsoluteUri: "https://jobs.example.com/apply" }] }]
        && RichDocumentCodec.Encode(copy).AsSpan().SequenceEqual(stored)
        && RichDocumentCodec.ContentHash(copy).AsSpan().SequenceEqual(RichDocumentCodec.ContentHash(document)), "codec round trip");

    var flat = PlainText.Flatten(document);
    Check(flat is [{ Text: "Hi there, [email removed]" }, { Text: "Apply" } apply] && apply.Locate(2) is ([0, 0], 2)
        && PlainText.Resolve(document, apply.Path, [0, 0]) is Text { Value: "Apply" }, "plain text and offset map");

    var normalized = Normalizer.Normalize("Senior C# / .ＮＥＴ Developer \u2013 $120\u202F000");
    var tokens = Tokenizer.Tokenize(normalized).Select(token => normalized.Text.Substring(token.Start, token.Length)).ToList();
    Check(string.Join('|', tokens) == "senior|c#|/|.net|developer|\u2013|$|120 000" && normalized.Map[^1] == 36 && Normalizer.FoldKey("café") == "cafe", "normalize and tokenize");

    var pack = LanguagePack.English;
    Check(pack is { Language: "en", ConfigVersion.Length: 64 } && pack.Ladders.ContainsKey("ii") && pack.Priority("staff") > pack.Priority("senior"), "language pack");
    Check(TitleCleaner.Clean("Senior Backend Engineer (m/w/d) " + char.ConvertFromUtf32(0x1F680)) == "Senior Backend Engineer"
        && TitleKeys.Derive("Sr. Software Engineer") == new TitleKeys("senior software engineer", "software engineer"), "title cleaning and keys");
    Check(new TitleMatcher(["Data Analyst", "RevOps Manager"]).Match("Sr. Manager, Revenue Operations") is { Fit: TitleFit.Strong, Wanted: "RevOps Manager", Matched.Count: 3 }, "title matching");
    Check(StructuredMapping.Default.MapEmploymentType("Full-time") == EmploymentType.FullTime, "structured mapping");
    Check(StructuredFields.ConfigVersionOf(pack, StructuredMapping.Default).Length == 64, "structured config version");
    var source = new JobRadar.Data.SourceRow(1, "greenhouse", "acme", "Acme", JobRadar.Data.SourceStatus.Active, false, null, null, DateTimeOffset.UnixEpoch);
    var structured = StructuredExtractor.Extract(posting, source);
    Check(structured is { Company.Value: "Acme", Department.Value: "Engineering", ConfigVersion.Length: 64 }, "structured fields");
    var posted = PostingDates.Posted(posting, source, new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
    Check(posted is { Confidence: Confidence.High, Value.Day: 2, SourcePath: "$.first_published" } && StructuredMapping.Default.ToMinorUnits(1.2345m, "KWD") == 1234, "posted date and minor units");
    var extracted = PostingExtractor.Extract(source, posting, DateTimeOffset.UnixEpoch.AddYears(60), new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
    Check(extracted is { Company: "Acme", Department: "Engineering", ExtractorVersion: 2, Evidence.Length: > 0 } && extracted.EffectiveAt == extracted.PostedAt, "posting extractor");

    // Discriminators after the other members, as AllowOutOfOrderMetadataProperties permits.
    var rules = RuleSet.Load("""
        { "schemaVersion": 1, "name": "Smoke", "threshold": 50, "concepts": [{ "id": "backend", "terms": ["backend", "c#"] }],
          "knockouts": [{ "id": "k", "concept": "backend", "fields": ["title"], "reason": "r", "type": "textConcept" }],
          "factors": [{ "id": "f", "maxPoints": 100, "concepts": ["backend"], "fieldWeights": { "title": 1 },
            "value": { "k": 2, "fn": "saturation" }, "missing": { "policy": "neutral" }, "type": "textConcepts" }] }
        """u8.ToArray());
    Check(rules is { Knockouts: [TextConceptKnockout { Fields: [TextField.Title] }], Factors: [TextConceptsFactor { Value: SaturationFunction { K: 2 } }] }, "rule set load");
    Check(RuleSet.Validate(rules with { Threshold = 101 }) is ["/threshold: must be from 0 to 100."], "rule set validation");
    var plan = ScoringPlan.Compile(rules);
    Check(plan.Matcher.Match("Senior C# backend", TextField.Title) is [{ Term: "c#", Start: 7, Length: 2 }, { Term: "backend", Start: 10 }]
        && ScoringPlan.CompanyKey("Acme, Inc.") == "acme inc" && new DecayEvaluator(DecayShape.Gauss, 0, 6, 48, 0.5).Evaluate(102) == 0.0625, "scoring plan");
    var scored = Scorer.Score(plan, CompiledProfile.Empty, new("C# backend", "", null, null, null, null, null, null, null), DateTimeOffset.UnixEpoch);
    Check(scored is { Score: 0, Excluded: true, Curated: false, Gap: 50, Knockouts: [{ Id: "k", Evidence.Matches.Count: 2 }], Reasons: ["f"] }
        && scored.Factors is [{ Type: "textConcepts", Points: 50, Evidence.Matches.Count: 2 }], "scorer");

    // A profile and one rule of each kind that uses it, stored and read back.
    Check(Profile.TryLoad("""{ "schemaVersion": 1, "titles": ["RN"], "levels": { "to": "mid" }, "pay": { "minimum": 30, "currency": "USD", "period": "hour" } }"""u8.ToArray(), out var profile, out _), "profile load");
    var profileRules = RuleSet.Load("""
        { "schemaVersion": 1, "name": "Smoke", "threshold": 50, "concepts": [],
          "knockouts": [{ "type": "titleMatch", "id": "t", "atLeast": "partial", "reason": "r" }, { "type": "levelRange", "id": "l", "stepsAbove": 0, "stepsBelow": 0, "reason": "r" }],
          "factors": [{ "type": "wantedWorkMode", "id": "m", "maxPoints": 50, "value": { "fn": "table", "values": { "wanted": 1 }, "default": 0 }, "missing": { "policy": "neutral" } },
            { "type": "payAgainstMinimum", "id": "p", "maxPoints": 50, "bound": "mid", "value": { "fn": "piecewiseLinear", "points": [[0, 0], [2, 1]] }, "missing": { "policy": "neutral" } }] }
        """u8.ToArray());
    var fitted = Scorer.Score(ScoringPlan.Compile(profileRules), CompiledProfile.Compile(profile ?? new(1)), new("Senior Registered Nurse", "", null, null, 6000, null, "USD", "hour", null), DateTimeOffset.UnixEpoch);
    Check(ScoreExplanation.Decode(ScoreExplanation.Encode(fitted)) is { Knockouts: [{ Id: "l", Evidence.Level: { Level: "senior", StepsOutside: 1 } }], Factors: [{ NotSet: true, Value: 1 }, { Points: 50, Evidence.PayRatio: 2 }] }, "profile scoring");

    // The embedded place names: "OH" is in Ohio, and a country alone isn't a place.
    var ohio = CompiledProfile.Compile(new(1, Places: ["Ohio"]));
    IReadOnlyList<string>? Elsewhere(params string[] locations) => ohio.Compare(new("Baker", "", null, "onsite", null, null, null, null, null) { Locations = locations }).ElsewhereIn;
    Check(Elsewhere("Columbus, OH") is null && Elsewhere("United States") is null && Elsewhere("United States", "Denver, CO") is ["Denver, CO"], "place names");

    // The embedded starter rules with an empty profile: a fresh posting gets everything but the 8 for benefits.
    var starter = Scorer.Score(ScoringPlan.Compile(DefaultRuleSet.Load()), CompiledProfile.Empty, new("Engineer", "", null, "hybrid", null, null, null, null, DateTimeOffset.UnixEpoch), DateTimeOffset.UnixEpoch);
    Check(starter is { Score: 92, Curated: true, Excluded: false, Factors.Count: 6 }, "starter rules");

    // Every migration on a fresh database, then one score saved and read back through the stores.
    var folder = Directory.CreateTempSubdirectory("jobradar-smoke-");
    try
    {
        var path = Path.Combine(folder.FullName, "smoke.db");
        Migrator.Migrate(path, Path.Combine(folder.FullName, "backups"), DateTimeOffset.UnixEpoch);
        await using var writer = new WriterService(path);
        var reader = new DatabaseReader(path);
        var (postings, scores) = (new PostingStore(writer, reader), new ScoreStore(writer, reader));
        var board = await new SourceStore(writer, reader).AddSourceAsync("greenhouse", "example-co", null);
        await postings.IngestAsync(board, [new(1, "1", "C# backend", "https://jobs.example.com/1", null, null)], false, DateTimeOffset.UnixEpoch);
        var id = postings.ListBySource(board).Single().Id;
        var version = await scores.AddRuleSetVersionAsync("Smoke", "{}", DateTimeOffset.UnixEpoch);
        await scores.ActivateRuleSetVersionAsync(version);
        await scores.SaveScoresAsync(version, [new(id, scored.Score, scored.Curated, scored.Excluded, ScoreExplanation.StaticPoints(scored), DateTimeOffset.UnixEpoch, ScoreExplanation.Encode(scored))]);
        Check(scores.GetActiveRuleSet()?.Version == version && scores.GetScore(id, version) is { StaticPoints: 50, Excluded: true } back
            && ScoreExplanation.Decode(back.Explanation) is { Excluded: true, Gap: 50, Knockouts: [{ Evidence.Matches: [{ Term: "c#", Start: 0, Length: 2 }, _] }] },
            "score storage");
    }
    finally
    {
        SqliteConnection.ClearAllPools();
        folder.Delete(recursive: true);
    }
    var newer = """{ "schemaVersion": 1, "factors": [{ "type": "age", "value": { "fn": "logistic" } }] }"""u8.ToArray();
    Check(Throws(() => RuleSet.Load(newer)).Contains("/factors/0/value/fn", StringComparison.Ordinal), "unknown value function");

    Console.WriteLine("PASS: sources Native AOT smoke test");
    return 0;
}
#pragma warning disable CA1031 // A smoke test reports every failure as a non-zero exit.
catch (Exception exception)
#pragma warning restore CA1031
{
    Console.Error.WriteLine($"FAIL: {exception.GetType().Name}: {exception.Message}");
    return 1;
}

static string Throws(Action action)
{
    try
    {
        action();
        return "";
    }
    catch (InvalidDataException exception)
    {
        return exception.Message;
    }
}

static void Check(bool ok, string what)
{
    if (!ok)
    {
        throw new InvalidOperationException($"check failed: {what}");
    }
}
