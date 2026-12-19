using JobRadar.Data;
using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Structured;
using JobRadar.Sources;
using JobRadar.Sources.Transforms;

namespace JobRadar.Extraction.Dates;

/// <summary>A posting's posted date, as the board gives it, and its effective date, which freshness is measured from.</summary>
public static class PostingDates
{
    private static readonly DateTimeOffset _earliest = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static Extracted<DateTimeOffset>? Posted(MappedPosting posting, SourceRow source, DateTimeOffset fetchedAt) =>
        Posted(posting, source, fetchedAt, StructuredMapping.Default);

    /// <summary>
    /// The PostedAt field's date, with the confidence the mapping gives the source's definition. None when it's missing,
    /// more than a day after the fetch (a clock or time zone error) or before 2000.
    /// </summary>
    public static Extracted<DateTimeOffset>? Posted(MappedPosting posting, SourceRow source, DateTimeOffset fetchedAt, StructuredMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(posting);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(mapping);
        if (!posting.Fields.TryGetValue(FieldTarget.PostedAt, out var field) || field.Value is not DateValue { Date: var date }
            || date > fetchedAt.AddDays(1) || date < _earliest)
        {
            return null;
        }

        return new(date, Origin.StructuredAts, field.Path, "dates.posted", mapping.PostedDateConfidence(source.DefinitionId), Caveats.None);
    }

    /// <summary>
    /// The earlier of the first sighting and the posted date. <paramref name="firstSighting"/> is when the posting's seen
    /// key was first seen, so a repost under the same key never resets freshness, and an old posting found late keeps
    /// its posted date. The path names what won: "firstSighting" or the posted date's path.
    /// </summary>
    public static Extracted<DateTimeOffset> Effective(DateTimeOffset firstSighting, Extracted<DateTimeOffset>? posted) =>
        posted is not null && posted.Value < firstSighting
            ? new(posted.Value, Origin.Derived, posted.SourcePath, "dates.effective", Confidence.High, Caveats.None)
            : new(firstSighting, Origin.Derived, "firstSighting", "dates.effective", Confidence.High, Caveats.None);
}
