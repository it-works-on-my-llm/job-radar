using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobRadar.Sources.Http;
using JobRadar.Sources.Transforms;

namespace JobRadar.Sources;

/// <summary>Why a list run stopped. Only SinglePage, EmptyPage, NoNext and NotModified are natural ends.</summary>
/// <remarks>These numbers are stored in fetch_run and must never change; new values get new numbers.</remarks>
public enum StopReason
{
    SinglePage = 0, EmptyPage = 1, NoNext = 2, NotModified = 3,
    MaxPages = 4, MaxRecords = 5, RepeatedPage = 6, OffHostNext = 7, ParseError = 8, FailedPage = 9, UnsupportedPagination = 10,
}

/// <summary>
/// One walk through a board's list. Only a complete run may later close postings that disappeared:
/// every page was Ok (or the first was 304) and the list ended naturally. FailureStatusCode is the HTTP status of the
/// page that failed, when it had one.
/// </summary>
public sealed record ListRun(
    IReadOnlyList<MappedPosting> Postings, int Skipped, int Pages, bool Complete, StopReason StopReason,
    FetchOutcome? Failure, bool NotModified, string? ETag, string? LastModified, int? FailureStatusCode = null);

/// <summary>Fetches every page of a board's list. Never throws on response content.</summary>
public static partial class ListFetcher
{
    public static async Task<ListRun> FetchAsync(
        CompiledDefinition definition, string board, HttpFetcher fetcher, ConditionalHeaders? conditional, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(fetcher);
        var list = definition.Definition.List;
        var pagination = list?.Pagination;
        var style = pagination?.Style ?? PaginationStyle.None;
        var postings = new List<MappedPosting>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var bodies = new HashSet<string>(StringComparer.Ordinal);
        var (pages, skipped) = (0, 0);
        (string? ETag, string? LastModified) first = default;
        ListRun Done(StopReason reason, bool complete, FetchOutcome? failure = null, int? status = null) =>
            new(postings, skipped, pages, complete, reason, failure, reason == StopReason.NotModified, first.ETag, first.LastModified, status);

        // nextLink reads HTML, which comes with #44.
        if (list?.Request is not { } spec || style == PaginationStyle.NextLink)
        {
            return Done(StopReason.UnsupportedPagination, complete: false);
        }

        JsonPath? nextPath = JsonPath.TryParse(pagination?.NextPath, out var parsed, out _) ? parsed : null;
        var maxPages = definition.Definition.Limits?.MaxPages ?? EngineLimits.MaxPages;
        var pageSize = pagination?.PageSize;
        var (offset, page) = (0, 1);
        string? cursor = null;
        Uri? nextUrl = null;
        while (true)
        {
            var built = nextUrl is not null
                ? RequestBuilder.BuildFromUrl(definition, spec, nextUrl)
                : RequestBuilder.Build(definition, WithParam(spec, pagination?.Param, style, cursor is not null), new(board, null, page, offset, cursor ?? "", pageSize));
            FetchResponse response;
            using (built.Request)
            {
                response = await fetcher.SendAsync(definition, built, pages == 0 ? conditional : null, cancellationToken).ConfigureAwait(false);
            }

            if (++pages == 1)
            {
                first = (response.ETag, response.LastModified);
                if (response.Outcome == FetchOutcome.NotModified)
                {
                    return Done(StopReason.NotModified, complete: true);
                }
            }

            if (response is not { Outcome: FetchOutcome.Ok, Body: { } body, FinalUrl: { } pageUrl })
            {
                return Done(StopReason.FailedPage, complete: false, response.Outcome, response.StatusCode);
            }

            if (!bodies.Add(Convert.ToHexString(SHA256.HashData(body))))
            {
                return Done(StopReason.RepeatedPage, complete: false);
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                return Done(StopReason.ParseError, complete: false);
            }

            using (document)
            {
                var mapped = RecordMapper.Map(definition, document.RootElement, new TransformContext(pageUrl));
                skipped += mapped.Skipped.Count;
                foreach (var posting in mapped.Records.Where(p => seen.Add(p.SourceJobId)))
                {
                    if (postings.Count == definition.MaxRecords)
                    {
                        return Done(StopReason.MaxRecords, complete: false);
                    }

                    postings.Add(posting);
                }

                if (mapped.Truncated)
                {
                    return Done(StopReason.MaxRecords, complete: false);
                }

                if (style == PaginationStyle.None)
                {
                    return Done(StopReason.SinglePage, complete: true);
                }

                if (mapped.Records.Count + mapped.Skipped.Count == 0)
                {
                    return Done(StopReason.EmptyPage, complete: true);
                }

                // These stops always apply. totalReached needs a total path and comes with Workday in v0.2.0.
                string? next = null;
                switch (style)
                {
                    case PaginationStyle.Offset:
                        offset += pageSize ?? 0;
                        break;
                    case PaginationStyle.Page:
                        page++;
                        break;
                    case PaginationStyle.Cursor:
                        cursor = Text(nextPath, document.RootElement) ?? "";
                        next = cursor;
                        break;
                    case PaginationStyle.NextUrl:
                        next = Text(nextPath, document.RootElement);
                        break;
                    default:
                        next = NextLink(response.Link);
                        break;
                }

                if (style is not (PaginationStyle.Offset or PaginationStyle.Page) && string.IsNullOrEmpty(next))
                {
                    return Done(StopReason.NoNext, complete: true);
                }

                if (style is PaginationStyle.NextUrl or PaginationStyle.LinkHeader)
                {
                    if (!Uri.TryCreate(pageUrl, next, out var resolved) || !RequestBuilder.IsAllowed(definition, resolved))
                    {
                        return Done(StopReason.OffHostNext, complete: false);
                    }

                    nextUrl = resolved;
                }
            }

            if (pages >= maxPages)
            {
                return Done(StopReason.MaxPages, complete: false);
            }
        }
    }

    /// <summary>The request with the style's query parameter added, unless the definition already places it.</summary>
    private static RequestSpec WithParam(RequestSpec spec, string? param, PaginationStyle style, bool hasCursor)
    {
        var placeholder = style switch
        {
            PaginationStyle.Offset => "{offset}",
            PaginationStyle.Page => "{page}",
            PaginationStyle.Cursor when hasCursor => "{cursor}",
            _ => null,
        };
        if (param is null || placeholder is null || spec.Query?.ContainsKey(param) == true)
        {
            return spec;
        }

        var query = new Dictionary<string, string>(spec.Query ?? new Dictionary<string, string>()) { [param] = placeholder };
        return spec with { Query = query };
    }

    private static string? Text(JsonPath? path, JsonElement root) =>
        path?.Evaluate(root) is [var node] ? node.ValueKind switch
        {
            JsonValueKind.String => node.GetString(),
            JsonValueKind.Number => node.GetRawText(),
            _ => null,
        } : null;

    /// <summary>The target of the RFC 8288 link whose rel (quoted or not, possibly several values) includes next.</summary>
    private static string? NextLink(string? header) =>
        header is null ? null : LinkValue().Matches(header)
            .Where(m => m.Groups["rel"].Value.Trim('"').Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("next", StringComparer.OrdinalIgnoreCase))
            .Select(m => m.Groups["url"].Value)
            .FirstOrDefault();

    [GeneratedRegex("""<(?<url>[^>]*)>[^,<]*?;\s*rel\s*=\s*(?<rel>"[^"]*"|[^;,\s]+)""")]
    private static partial Regex LinkValue();
}
