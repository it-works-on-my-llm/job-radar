using JobRadar.Data;
using JobRadar.Sources.RichText;
using JobRadar.Sources.Transforms;

namespace JobRadar.Sources;

/// <summary>
/// Stores a saved run's postings; <see cref="OnRunAsync"/> is <see cref="SourceRunner"/>'s onRun. Each
/// description is sanitized against its posting's URL, contacts stripped, and stored once by content hash.
/// <paramref name="extract"/> turns a posting into its stored fields, given its source, the seen key's first
/// sighting and the fetch time; the app passes the extraction project's PostingExtractor.Extract, so this layer
/// doesn't depend on extraction. Without it, no fields are stored. <paramref name="score"/> scores new and changed
/// postings against the active rule set as of the fetch time; the app passes the rating project's IngestScorer.Score.
/// Without it, or with no active rule set, nothing is scored.
/// </summary>
public sealed class PostingIngest(
    PostingStore store, TimeProvider? time = null, Func<SourceRow, MappedPosting, DateTimeOffset, DateTimeOffset, PostingFields?>? extract = null,
    ScorePostings? score = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>
    /// A run answered by 304 lists nothing, so it closes nothing and only marks the board's open postings
    /// as seen today. Any other run is ingested; only a complete one closes postings it no longer lists.
    /// The grace period is <see cref="PostingStore.DefaultGraceDays"/> until settings exist. With an extractor, the
    /// run's first sightings are read once; a key not seen before is first seen now.
    /// Returns the ids of the new and reposted postings that are Curated and not dismissed.
    /// </summary>
    public async Task<IReadOnlyList<long>> OnRunAsync(SourceRow source, ListRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(run);
        var now = _time.GetUtcNow();
        if (run.NotModified)
        {
            await store.TouchOpenAsync(source.Id, now, cancellationToken).ConfigureAwait(false);
            return [];
        }

        var keys = run.Postings.Select(posting => SeenKey.Compute(source.DefinitionId, source.BoardKey, posting.SourceJobId)).ToList();
        var firstSightings = extract is null ? null : store.FirstSightings(keys);
        var incoming = run.Postings.Select((posting, i) => Incoming(keys[i], posting) with
        {
            // firstSightings is set whenever extract is, and Invoke runs only when extract is set.
            Fields = extract?.Invoke(source, posting, firstSightings!.GetValueOrDefault(keys[i], now), now),
        }).ToList();
        var result = await store.IngestAsync(source.Id, incoming, run.Complete, now, PostingStore.DefaultGraceDays, score, cancellationToken).ConfigureAwait(false);
        return result.NewCurated;
    }

    private static IncomingPosting Incoming(long key, MappedPosting posting)
    {
        if (posting.Fields.TryGetValue(FieldTarget.DescriptionHtml, out var field) && field.Value is TextValue html
            && Uri.TryCreate(posting.ListingUrl, UriKind.Absolute, out var baseUrl)
            && HtmlSanitizer.Sanitize(html.Text, baseUrl).Document is { Blocks.Length: > 0 } document)
        {
            return new(key, posting.SourceJobId, posting.Title, posting.ListingUrl, RichDocumentCodec.ContentHash(document), RichDocumentCodec.Encode(document));
        }

        return new(key, posting.SourceJobId, posting.Title, posting.ListingUrl, null, null);
    }
}
