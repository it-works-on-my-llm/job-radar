using JobRadar.Data;
using JobRadar.Sources.RichText;
using JobRadar.Sources.Transforms;

namespace JobRadar.Sources;

/// <summary>
/// Stores a saved run's postings; <see cref="OnRunAsync"/> is <see cref="SourceRunner"/>'s onRun. Each
/// description is sanitized against its posting's URL, contacts stripped, and stored once by content hash.
/// </summary>
public sealed class PostingIngest(PostingStore store, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>
    /// A run answered by 304 lists nothing, so it closes nothing and only marks the board's open postings
    /// as seen today. Any other run is ingested; only a complete one closes postings it no longer lists.
    /// The grace period is <see cref="PostingStore.DefaultGraceDays"/> until settings exist.
    /// </summary>
    public async Task OnRunAsync(SourceRow source, ListRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(run);
        var now = _time.GetUtcNow();
        if (run.NotModified)
        {
            await store.TouchOpenAsync(source.Id, now, cancellationToken).ConfigureAwait(false);
            return;
        }

        var incoming = run.Postings.Select(posting => Incoming(source, posting)).ToList();
        await store.IngestAsync(source.Id, incoming, run.Complete, now, PostingStore.DefaultGraceDays, cancellationToken).ConfigureAwait(false);
    }

    private static IncomingPosting Incoming(SourceRow source, MappedPosting posting)
    {
        var key = SeenKey.Compute(source.DefinitionId, source.BoardKey, posting.SourceJobId);
        if (posting.Fields.TryGetValue(FieldTarget.DescriptionHtml, out var field) && field.Value is TextValue html
            && Uri.TryCreate(posting.ListingUrl, UriKind.Absolute, out var baseUrl)
            && HtmlSanitizer.Sanitize(html.Text, baseUrl).Document is { Blocks.Length: > 0 } document)
        {
            return new(key, posting.SourceJobId, posting.Title, posting.ListingUrl, RichDocumentCodec.ContentHash(document), RichDocumentCodec.Encode(document));
        }

        return new(key, posting.SourceJobId, posting.Title, posting.ListingUrl, null, null);
    }
}
