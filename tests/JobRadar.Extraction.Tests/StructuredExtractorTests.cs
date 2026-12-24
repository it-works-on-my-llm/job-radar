using JobRadar.Data;
using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Structured;
using JobRadar.Sources;
using JobRadar.Sources.Transforms;

namespace JobRadar.Extraction.Tests;

// Postings are synthetic and shaped like the Greenhouse, Lever and Ashby definitions' output, with their paths.
public sealed class StructuredExtractorTests
{
    private static readonly SourceRow _lever = new(1, "lever", "acme", "Acme Inc", SourceStatus.Active, false, null, null, DateTimeOffset.UnixEpoch);

    [Fact]
    public void ALeverSalaryRangeIsRead()
    {
        var salary = Salary(120000m, 150000m, "USD", "per-year-salary")!;
        Assert.Equal((new Salary(120000m, 150000m, "USD", SalaryPeriod.Year), Confidence.High, Caveats.None), (salary.Value, salary.Confidence, salary.Flags));
        Assert.Equal((Origin.StructuredAts, "$.salaryRange.min, $.salaryRange.max, $.salaryRange.currency, $.salaryRange.interval", "structured.salary"),
            (salary.Origin, salary.SourcePath, salary.RuleId));
    }

    [Fact]
    public void SalaryEdgesAreFlagged()
    {
        Assert.Equal((new Salary(120000m, null, "USD", SalaryPeriod.Year), Confidence.High, Caveats.PartialRange), Read(Salary(120000m, null, "USD", "yearly")));
        Assert.Equal((new Salary(150000m, 120000m, "USD", SalaryPeriod.Year), Confidence.Low, Caveats.Implausible), Read(Salary(150000m, 120000m, "USD", "year")));
        Assert.Equal("USD", Salary(1m, 2m, "usd ", "hour")!.Value.Currency);
        Assert.Null(Salary(1m, 2m, "US$", "hour")!.Value.Currency);
        Assert.Equal((new Salary(1m, 2m, null, SalaryPeriod.Unknown), Confidence.Medium, Caveats.Inferred), Read(Salary(1m, 2m, null, null)));
        Assert.Equal((new Salary(100m, null, "EUR", SalaryPeriod.Month), Confidence.Low, Caveats.Implausible | Caveats.PartialRange), Read(Salary(100m, -5m, "EUR", "monthly")));
        Assert.Null(Salary(null, null, "USD", "year"));

        static (Salary, Confidence, Caveats) Read(Extracted<Salary>? s) => (s!.Value, s.Confidence, s.Flags);
    }

    [Theory]
    [InlineData("Engineer", "OnSite", null, WorkplaceType.Onsite, Origin.StructuredAts, Confidence.High, Caveats.None)]
    [InlineData("Engineer (Hybrid)", "remote", null, WorkplaceType.Remote, Origin.StructuredAts, Confidence.High, Caveats.Conflict)]
    [InlineData("Engineer", null, "Remote - US", WorkplaceType.Remote, Origin.Derived, Confidence.Medium, Caveats.None)]
    [InlineData("Engineer", null, "Remote or Hybrid", WorkplaceType.Hybrid, Origin.Derived, Confidence.Medium, Caveats.None)]
    [InlineData("Engineer", "flexible", "Berlin", WorkplaceType.Unknown, Origin.StructuredAts, Confidence.Low, Caveats.None)]
    public void WorkplaceIsMappedOrFoundInWords(string title, string? workplace, string? location, WorkplaceType value, Origin origin, Confidence confidence, Caveats flags)
    {
        var found = Extract(title, (FieldTarget.WorkplaceType, workplace, "$.workplaceType"), (FieldTarget.Location, location, "$.location")).Workplace!;
        Assert.Equal((value, origin, confidence, flags), (found.Value, found.Origin, found.Confidence, found.Flags));
        Assert.Equal(origin == Origin.Derived ? ("$.location", "structured.workplace.tokens") : ("$.workplaceType", "structured.workplace"), (found.SourcePath, found.RuleId));
    }

    [Theory]
    [InlineData("Remote Sensing Scientist", "Denver, CO")]
    [InlineData("Hybrid Cloud Architect", null)]
    public void WorkplaceWordsOutsideATitleSuffixNameNoMode(string title, string? location) =>
        Assert.Null(Extract(title, (FieldTarget.Location, location, "$.location")).Workplace);

    [Theory]
    [InlineData("Hybrid Cloud Architect (Remote)", null, null, WorkplaceType.Remote, Origin.Derived, Confidence.Medium, Caveats.None, "title")]
    [InlineData("Engineer - Hybrid", "remote", null, WorkplaceType.Remote, Origin.StructuredAts, Confidence.High, Caveats.Conflict, "$.workplaceType")]
    [InlineData("Remote Sensing Scientist", null, "Remote - US", WorkplaceType.Remote, Origin.Derived, Confidence.Medium, Caveats.None, "$.location")]
    public void ATitleNamesAModeOnlyInItsSuffix(
        string title, string? workplace, string? location, WorkplaceType value, Origin origin, Confidence confidence, Caveats flags, string path)
    {
        var found = Extract(title, (FieldTarget.WorkplaceType, workplace, "$.workplaceType"), (FieldTarget.Location, location, "$.location")).Workplace!;
        Assert.Equal((value, origin, confidence, flags, path), (found.Value, found.Origin, found.Confidence, found.Flags, found.SourcePath));
    }

    [Theory]
    [InlineData("Full-time", EmploymentType.FullTime, Confidence.High)]
    [InlineData("FullTime", EmploymentType.FullTime, Confidence.High)]
    [InlineData("Internship", EmploymentType.Internship, Confidence.High)]
    [InlineData("Contractor", EmploymentType.Contract, Confidence.High)]
    [InlineData("Seasonal", EmploymentType.Unknown, Confidence.Low)]
    public void EmploymentTypeIsMapped(string text, EmploymentType value, Confidence confidence)
    {
        var found = Extract("Engineer", (FieldTarget.EmploymentType, text, "$.employmentType")).EmploymentType!;
        Assert.Equal((value, confidence, "$.employmentType", "structured.employmentType"), (found.Value, found.Confidence, found.SourcePath, found.RuleId));
        Assert.Null(Extract("Engineer").EmploymentType);
    }

    [Fact]
    public void LocationsAreSplit()
    {
        var found = Extract("Engineer", (FieldTarget.Location, "Berlin; Munich | Remote - US / Berlin", "$.categories.location")).Locations!;
        Assert.Equal(["Berlin", "Munich", "US"], found.Value);
        Assert.Equal((Origin.StructuredAts, Confidence.High, "$.categories.location", "structured.locations"), (found.Origin, found.Confidence, found.SourcePath, found.RuleId));
        Assert.Equal(["a", "b"], Extract("Engineer", (FieldTarget.Location, "a\nb\r\nA", "$.location")).Locations!.Value);
        Assert.Equal(20, Extract("Engineer", (FieldTarget.Location, string.Join(';', Enumerable.Range(0, 25)), "$.location")).Locations!.Value.Count);
    }

    [Theory]
    [InlineData("USA - Remote", "USA")]
    [InlineData("USA \u2013 Remote", "USA")]
    [InlineData("US Remote", "US")]
    [InlineData("US, remote", "US")]
    [InlineData("Denver, CO (Hybrid)", "Denver, CO")]
    [InlineData("Denver, CO [In office]", "Denver, CO")]
    [InlineData("Denver, CO On-site", "Denver, CO")]
    [InlineData("Denver (CO) - Remote", "Denver (CO)")]
    [InlineData("Denver, CO - Hybrid/Remote", "Denver, CO")]
    [InlineData("Denver, CO (Remote or Hybrid)", "Denver, CO")]
    [InlineData("Remote - US (Hybrid)", "US")]
    public void ATrailingWorkplaceWordIsDropped(string text, string place) =>
        Assert.Equal([place], Extract("Baker", (FieldTarget.Location, text, "$.location")).Locations!.Value);

    [Theory]
    [InlineData("Denver, CO")]
    [InlineData("Denver (CO)")]
    [InlineData("Farremote")]
    [InlineData("Hybridville")]
    [InlineData("Old Remote Mill")]
    [InlineData("Denver (CO, Remote)")]
    public void OtherLocationsStayAsWritten(string text) =>
        Assert.Equal([text], Extract("Baker", (FieldTarget.Location, text, "$.location")).Locations!.Value);

    [Fact]
    public void ALeadingWorkplaceWordIsDroppedAsBefore() =>
        Assert.Equal(["Office Park"], Extract("Baker", (FieldTarget.Location, "Remote Office Park", "$.location")).Locations!.Value);

    [Theory]
    [InlineData("USA - Remote", WorkplaceType.Remote)]
    [InlineData("Denver, CO (Hybrid)", WorkplaceType.Hybrid)]
    [InlineData("New York, NY\nUSA - Remote", WorkplaceType.Remote)]
    public void TheWorkModeStillReadsTheFullLocations(string text, WorkplaceType mode) =>
        Assert.Equal(mode, Extract("Baker", (FieldTarget.Location, text, "$.location")).Workplace!.Value);

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("Remote")]
    [InlineData("Remote or Hybrid")]
    [InlineData("Hybrid; On-site")]
    [InlineData("Remote (Hybrid)")]
    [InlineData("Hybrid/Remote")]
    public void EmptyAndWorkplaceOnlyTextsGiveNoLocations(string text) =>
        Assert.Null(Extract("Engineer", (FieldTarget.Location, text, "$.location")).Locations);

    [Fact]
    public void CompanyFallsBackToTheSource()
    {
        Assert.Equal(("Widgets Ltd", Origin.StructuredAts, Confidence.High), Company(Extract("Engineer", (FieldTarget.Company, " Widgets Ltd", "$.company_name")).Company));
        Assert.Equal(("Acme Inc", Origin.Derived, Confidence.Low), Company(Extract("Engineer").Company));
        Assert.Equal(("acme", Origin.Derived, Confidence.Low), Company(StructuredExtractor.Extract(Posting("Engineer"), _lever with { DisplayName = null }).Company));
        Assert.Equal("Platform, Data", Extract("Engineer", (FieldTarget.Department, "Platform, Data", "$.departments[*].name")).Department!.Value);

        static (string, Origin, Confidence) Company(Extracted<string>? c) => (c!.Value, c.Origin, c.Confidence);
    }

    [Fact]
    public void EveryValueNamesItsProvenance()
    {
        var fields = Extract(
            "Senior Engineer (Remote)",
            (FieldTarget.SalaryMin, 1m, "$.salaryRange.min"),
            (FieldTarget.SalaryMax, 2m, "$.salaryRange.max"),
            (FieldTarget.WorkplaceType, "remote", "$.workplaceType"),
            (FieldTarget.EmploymentType, "Full-time", "$.categories.commitment"),
            (FieldTarget.Location, "Berlin", "$.categories.location"),
            (FieldTarget.Company, "Acme", "$.company"),
            (FieldTarget.Department, "Platform", "$.categories.department"));
        var all = new (Origin, string, string)?[]
        {
            P(fields.Salary), P(fields.Workplace), P(fields.EmploymentType), P(fields.Locations), P(fields.Company), P(fields.Department),
        };
        Assert.All(all, p =>
        {
            Assert.Equal(Origin.StructuredAts, p!.Value.Item1);
            Assert.StartsWith("$.", p.Value.Item2, StringComparison.Ordinal);
            Assert.StartsWith("structured.", p.Value.Item3, StringComparison.Ordinal);
        });
        Assert.Equal(StructuredFields.ConfigVersionOf(LanguagePack.English, StructuredMapping.Default), fields.ConfigVersion);

        static (Origin, string, string)? P<T>(Extracted<T>? e) => e is null ? null : (e.Origin, e.SourcePath, e.RuleId);
    }

    private static Extracted<Salary>? Salary(decimal? min, decimal? max, string? currency, string? period) => Extract(
        "Engineer",
        (FieldTarget.SalaryMin, min, "$.salaryRange.min"),
        (FieldTarget.SalaryMax, max, "$.salaryRange.max"),
        (FieldTarget.SalaryCurrency, currency, "$.salaryRange.currency"),
        (FieldTarget.SalaryPeriod, period, "$.salaryRange.interval")).Salary;

    private static StructuredFields Extract(string title, params (FieldTarget Target, object? Value, string Path)[] fields) =>
        StructuredExtractor.Extract(Posting(title, fields), _lever);

    /// <summary>A posting as the mapper gives it: a missing value is left out, as a definition without that path would.</summary>
    private static MappedPosting Posting(string title, params (FieldTarget Target, object? Value, string Path)[] fields) => new(
        "1", title, "https://example.com/jobs/1",
        new Dictionary<FieldTarget, MappedField>(fields.Where(f => f.Value is not null).Select(f => KeyValuePair.Create(
            f.Target, new MappedField(f.Value is decimal d ? new NumberValue(d) : new TextValue((string)f.Value!), f.Path, [])))));
}
