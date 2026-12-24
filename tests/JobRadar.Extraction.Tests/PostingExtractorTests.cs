using System.IO.Compression;
using System.Text.Json;
using JobRadar.Data;
using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Structured;
using JobRadar.Sources;
using JobRadar.Sources.Transforms;

namespace JobRadar.Extraction.Tests;

// Postings are synthetic and shaped like the Lever and Greenhouse definitions' output, with their paths.
public sealed class PostingExtractorTests
{
    private static readonly DateTimeOffset _fetchedAt = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _firstSighting = new(2026, 11, 10, 8, 0, 0, TimeSpan.Zero);
    private static readonly string[] _evidenceProperties = ["field", "origin", "sourcePath", "ruleId", "confidence", "flags"];

    [Fact]
    public void StoredCodesArePinned()
    {
        Assert.Equal([0, 1, 2, 3], new[] { WorkplaceType.Unknown, WorkplaceType.Remote, WorkplaceType.Hybrid, WorkplaceType.Onsite }.Select(v => (int)v));
        Assert.Equal(
            [0, 1, 2, 3, 4, 5],
            new[] { EmploymentType.Unknown, EmploymentType.FullTime, EmploymentType.PartTime, EmploymentType.Contract, EmploymentType.Temporary, EmploymentType.Internship }.Select(v => (int)v));
        Assert.Equal(
            [0, 1, 2, 3, 4, 5],
            new[] { SalaryPeriod.Unknown, SalaryPeriod.Year, SalaryPeriod.Month, SalaryPeriod.Week, SalaryPeriod.Day, SalaryPeriod.Hour }.Select(v => (int)v));
        Assert.Equal([0, 1, 2], new[] { Confidence.High, Confidence.Medium, Confidence.Low }.Select(v => (int)v));
    }

    [Fact]
    public void ALeverPostingGivesEveryStoredField()
    {
        var fields = PostingExtractor.Extract(Lever, LeverPosting(150000m), _firstSighting, _fetchedAt);

        Assert.Equal(
            new PostingFields(
                "Sr. Software Engineer", "senior software engineer", "software engineer", "senior", 0, "Acme Inc", "Engineering",
                """["Berlin","US"]""", 1, 1, 12000000, 15000000, "USD", 1, 1793577600, 1793577600, null,
                StructuredFields.ConfigVersionOf(LanguagePack.English, StructuredMapping.Default), 2),
            fields with { Evidence = null });
    }

    [Fact]
    public void TheEvidenceNamesEachValuesProvenance()
    {
        using var evidence = Evidence(PostingExtractor.Extract(Lever, LeverPosting(150000m), _firstSighting, _fetchedAt));
        var root = evidence.RootElement;
        Assert.Equal((1, "Sr"), (root.GetProperty("format").GetInt32(), root.GetProperty("seniorityWords").GetString()));
        var values = root.GetProperty("values").EnumerateArray()
            .Select(v => string.Join(" | ", _evidenceProperties.Select(p => v.GetProperty(p).GetString())));
        Assert.Equal(
            [
                "seniority | derived | $.text | titles.seniority | high | none",
                "salary | structuredAts | $.salaryRange.min, $.salaryRange.max, $.salaryRange.currency, $.salaryRange.interval | structured.salary | high | none",
                "workplace | derived | $.text, $.categories.location | structured.workplace.tokens | medium | none",
                "employmentType | structuredAts | $.categories.commitment | structured.employmentType | high | none",
                "locations | structuredAts | $.categories.location | structured.locations | high | none",
                "company | derived | source.displayName | structured.company | low | none",
                "department | structuredAts | $.categories.department | structured.department | high | none",
                "posted | structuredAts | $.createdAt | dates.posted | high | none",
                "effective | derived | $.createdAt | dates.effective | high | none",
            ],
            values);
    }

    [Fact]
    public void AGreenhousePostingWithoutSalaryOrWorkplaceLeavesThemOut()
    {
        var source = new SourceRow(2, "greenhouse", "acme", "Acme", SourceStatus.Active, false, null, null, DateTimeOffset.UnixEpoch);
        var posting = Posting(
            "Backend Engineer",
            (FieldTarget.Title, new TextValue("Backend Engineer"), "$.title"),
            (FieldTarget.Location, new TextValue("Denver, CO"), "$.location.name"),
            (FieldTarget.Department, new TextValue("Platform"), "$.departments[*].name"),
            (FieldTarget.PostedAt, new DateValue(new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero)), "$.first_published"));

        var fields = PostingExtractor.Extract(source, posting, _firstSighting, _fetchedAt);

        Assert.Equal(
            new PostingFields(
                "Backend Engineer", "backend engineer", "backend engineer", null, null, "Acme", "Platform", """["Denver, CO"]""",
                null, null, null, null, null, null, 1795132800, 1794297600, null, fields.ConfigVersion, 2),
            fields with { Evidence = null });
    }

    [Fact]
    public void ExtractingTwiceGivesEqualFields()
    {
        var first = PostingExtractor.Extract(Lever, LeverPosting(150000m), _firstSighting, _fetchedAt);
        var second = PostingExtractor.Extract(Lever, LeverPosting(150000m), _firstSighting, _fetchedAt);

        Assert.Equal(first.Hash(), second.Hash());
        Assert.NotEqual(first.Hash(), PostingExtractor.Extract(Lever, LeverPosting(160000m), _firstSighting, _fetchedAt).Hash());
    }

    private static SourceRow Lever => new(1, "lever", "acme", "Acme Inc", SourceStatus.Active, false, null, null, DateTimeOffset.UnixEpoch);

    private static MappedPosting LeverPosting(decimal max) => Posting(
        "Sr. Software Engineer - Remote",
        (FieldTarget.Title, new TextValue("Sr. Software Engineer - Remote"), "$.text"),
        (FieldTarget.SalaryMin, new NumberValue(120000m), "$.salaryRange.min"),
        (FieldTarget.SalaryMax, new NumberValue(max), "$.salaryRange.max"),
        (FieldTarget.SalaryCurrency, new TextValue("USD"), "$.salaryRange.currency"),
        (FieldTarget.SalaryPeriod, new TextValue("per-year-salary"), "$.salaryRange.interval"),
        (FieldTarget.EmploymentType, new TextValue("Full-time"), "$.categories.commitment"),
        (FieldTarget.Location, new TextValue("Berlin; Remote - US"), "$.categories.location"),
        (FieldTarget.Department, new TextValue("Engineering"), "$.categories.department"),
        (FieldTarget.PostedAt, new DateValue(new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero)), "$.createdAt"));

    private static MappedPosting Posting(string title, params (FieldTarget Target, Value Value, string Path)[] fields) => new(
        "1", title, "https://example.com/jobs/1", fields.ToDictionary(f => f.Target, f => new MappedField(f.Value, f.Path, [])));

    private static JsonDocument Evidence(PostingFields fields)
    {
        using var input = new MemoryStream(fields.Evidence!);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);
        return JsonDocument.Parse(brotli);
    }
}
