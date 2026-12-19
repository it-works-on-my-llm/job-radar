using JobRadar.Data;
using JobRadar.Extraction.Dates;
using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Structured;
using JobRadar.Sources;
using JobRadar.Sources.Transforms;

namespace JobRadar.Extraction.Tests;

// Postings are synthetic and shaped like the definitions' output, with their paths.
public sealed class PostingDatesTests
{
    private static readonly DateTimeOffset _fetchedAt = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AGreenhouseFirstPublishedDateIsHigh()
    {
        var posted = PostingDates.Posted(Posting(new DateTimeOffset(2026, 11, 2, 9, 15, 0, TimeSpan.FromHours(-5)), "$.first_published"), Source("greenhouse"), _fetchedAt)!;
        Assert.Equal((new DateTimeOffset(2026, 11, 2, 14, 15, 0, TimeSpan.Zero), Origin.StructuredAts, "$.first_published", "dates.posted", Confidence.High, Caveats.None),
            (posted.Value, posted.Origin, posted.SourcePath, posted.RuleId, posted.Confidence, posted.Flags));
    }

    [Theory]
    [InlineData("ashby", "$.publishedAt")]
    [InlineData("workable", "$.published")]
    public void AshbyAndUnlistedDefinitionsAreMedium(string definition, string path) =>
        Assert.Equal(Confidence.Medium, PostingDates.Posted(Posting(_fetchedAt.AddDays(-3), path), Source(definition), _fetchedAt)!.Confidence);

    [Fact]
    public void DatesTooFarAheadOrTooOldAreDropped()
    {
        Assert.Null(Posted(_fetchedAt.AddDays(2)));
        Assert.Equal(_fetchedAt.AddDays(1), Posted(_fetchedAt.AddDays(1))!.Value);
        Assert.Null(Posted(new DateTimeOffset(1999, 12, 31, 0, 0, 0, TimeSpan.Zero)));
        Assert.Null(PostingDates.Posted(Posting(null, "$.first_published"), Source("greenhouse"), _fetchedAt));

        static Extracted<DateTimeOffset>? Posted(DateTimeOffset date) => PostingDates.Posted(Posting(date, "$.first_published"), Source("greenhouse"), _fetchedAt);
    }

    [Fact]
    public void TheEffectiveDateIsTheEarlierOfFirstSightingAndPosted()
    {
        var firstSighting = new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero);
        var early = PostingDates.Posted(Posting(new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero), "$.first_published"), Source("greenhouse"), _fetchedAt);
        var late = PostingDates.Posted(Posting(new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero), "$.first_published"), Source("greenhouse"), _fetchedAt);
        Assert.Equal((early!.Value, "$.first_published"), Read(PostingDates.Effective(firstSighting, early)));
        Assert.Equal((firstSighting, "firstSighting"), Read(PostingDates.Effective(firstSighting, late)));
        Assert.Equal((firstSighting, "firstSighting"), Read(PostingDates.Effective(firstSighting, null)));
        var effective = PostingDates.Effective(firstSighting, early);
        Assert.Equal((Origin.Derived, "dates.effective", Confidence.High, Caveats.None), (effective.Origin, effective.RuleId, effective.Confidence, effective.Flags));

        static (DateTimeOffset, string) Read(Extracted<DateTimeOffset> e) => (e.Value, e.SourcePath);
    }

    private static SourceRow Source(string definition) => new(1, definition, "acme", "Acme", SourceStatus.Active, false, null, null, DateTimeOffset.UnixEpoch);

    private static MappedPosting Posting(DateTimeOffset? posted, string path) => new(
        "1", "Engineer", "https://example.com/jobs/1",
        posted is { } date ? new Dictionary<FieldTarget, MappedField> { [FieldTarget.PostedAt] = new(new DateValue(date), path, []) } : []);
}
