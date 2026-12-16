using System.Net;
using System.Net.Http.Headers;

namespace JobRadar.Sources.Http;

/// <remarks>These numbers are stored in fetch_run and must never change; new values get new numbers.</remarks>
public enum FetchOutcome
{
    Ok = 0, NotModified = 1, NotFound = 2, Blocked = 3, ClientError = 4, ServerError = 5,
    Redirect = 6, OffHostRedirect = 7, TooManyRedirects = 8, TooLarge = 9, Timeout = 10, NetworkError = 11, BuildError = 12,
}

/// <summary>Validators from the last successful fetch, sent as If-None-Match and If-Modified-Since.</summary>
public sealed record ConditionalHeaders(string? ETag, string? LastModified);

/// <summary>
/// Everything kept from a response; nothing else is logged or stored. Body is set only for Ok.
/// RedirectHost names only the host of a refused redirect.
/// </summary>
public sealed record FetchResponse(
    FetchOutcome Outcome, int? StatusCode = null, Uri? FinalUrl = null, byte[]? Body = null, string? ContentType = null,
    string? ETag = null, string? LastModified = null, string? Link = null, TimeSpan? RetryAfter = null, string? RedirectHost = null);

/// <summary>The app's one HttpClient: no cookies, no automatic redirects, a cap on every body.</summary>
public sealed class HttpFetcher : IDisposable
{
    public const int MaxRedirects = 5;
    private static readonly TimeSpan _maxRetryAfter = TimeSpan.FromHours(24);
    private readonly HttpClient _client;
    private readonly TimeProvider _time;
    private readonly HostRateLimiter? _limiter;

    /// <summary>
    /// Uses no proxy unless the user configured one. With a limiter (one for the whole app), each
    /// request waits its host's turn first.
    /// </summary>
    public HttpFetcher(Uri? proxy = null, TimeProvider? time = null, HostRateLimiter? limiter = null)
        : this(CreateHandler(proxy), time, limiter)
    {
    }

    internal HttpFetcher(HttpMessageHandler handler, TimeProvider? time = null, HostRateLimiter? limiter = null)
    {
        Handler = handler;
        _client = new HttpClient(handler)
        {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        _time = time ?? TimeProvider.System;
        _limiter = limiter;
    }

    /// <summary>The handler in use, so tests can check the public constructor's settings.</summary>
    internal HttpMessageHandler Handler { get; }

    public void Dispose() => _client.Dispose();

    /// <summary>
    /// Internal so only tests can adjust it (to trust a throwaway loopback certificate). No public
    /// constructor or setting changes certificate validation.
    /// </summary>
    internal static SocketsHttpHandler CreateHandler(Uri? proxy) => new()
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        MaxConnectionsPerServer = 4,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = proxy is not null,
        Proxy = proxy is null ? null : new WebProxy(proxy),
    };

    /// <summary>
    /// Sends a built request, following at most five redirects by hand. A timeout gives Timeout;
    /// the caller's own cancellation throws.
    /// </summary>
    public async Task<FetchResponse> SendAsync(CompiledDefinition definition, BuildResult request, ConditionalHeaders? conditional, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Request is not { RequestUri: { } uri } first)
        {
            return new(FetchOutcome.BuildError);
        }

        // The host's lease covers the whole request, redirect hops included. The wait for it
        // doesn't count against the request timeout. Validation guarantees initialRps.
        using var lease = _limiter is null ? null : await _limiter.AcquireAsync(
            uri.IdnHost, definition.Definition.Politeness?.InitialRps ?? 1, cancellationToken).ConfigureAwait(false);
        var maxBytes = definition.Definition.Limits?.MaxBytes ?? EngineLimits.MaxBytes;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(definition.Definition.Limits?.TimeoutSeconds ?? EngineLimits.TimeoutSeconds));
        var method = first.Method;
        var body = first.Content is null ? null : await first.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var bodyType = first.Content?.Headers.ContentType;
        try
        {
            for (var hop = 0; ; hop++)
            {
                // A fresh message every hop: a sent HttpRequestMessage is never reused.
                using var message = CreateMessage(first, method, uri, body, bodyType, conditional);
                using var response = await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                {
                    if (hop == MaxRedirects)
                    {
                        return new(FetchOutcome.TooManyRedirects, status, uri);
                    }

                    var next = new Uri(uri, location);
                    if (!RequestBuilder.IsAllowed(definition, next))
                    {
                        return new(FetchOutcome.OffHostRedirect, status, uri, RedirectHost: next.IdnHost);
                    }

                    if (status is 301 or 302 or 303)
                    {
                        (method, body) = (HttpMethod.Get, null);
                    }

                    uri = next;
                    continue;
                }

                return await Complete(response, uri, maxBytes, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(FetchOutcome.Timeout, FinalUrl: uri);
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            return new(FetchOutcome.NetworkError, FinalUrl: uri);
        }
    }

    /// <summary>A request carrying the built request's headers (allowlisted ones and User-Agent) plus the validators.</summary>
    private static HttpRequestMessage CreateMessage(HttpRequestMessage built, HttpMethod method, Uri uri, byte[]? body, MediaTypeHeaderValue? bodyType, ConditionalHeaders? conditional)
    {
        var message = new HttpRequestMessage(method, uri);
        foreach (var header in built.Headers.NonValidated)
        {
            message.Headers.TryAddWithoutValidation(header.Key, (IEnumerable<string>)header.Value);
        }

        if (conditional?.ETag is { } etag)
        {
            message.Headers.TryAddWithoutValidation("If-None-Match", etag);
        }

        if (conditional?.LastModified is { } lastModified)
        {
            message.Headers.TryAddWithoutValidation("If-Modified-Since", lastModified);
        }

        if (body is not null)
        {
            message.Content = new ByteArrayContent(body);
            message.Content.Headers.ContentType = bodyType;
        }

        return message;
    }

    /// <summary>Classifies a final response and, for Ok only, reads its body within maxBytes.</summary>
    private async Task<FetchResponse> Complete(HttpResponseMessage response, Uri uri, long maxBytes, CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        var outcome = Classify(status);
        var content = response.Content.Headers;
        byte[]? bytes = null;
        if (outcome == FetchOutcome.Ok)
        {
            bytes = content.ContentLength > maxBytes ? null : await ReadCapped(response.Content, maxBytes, cancellationToken).ConfigureAwait(false);
            outcome = bytes is null ? FetchOutcome.TooLarge : outcome;
        }

        return new(
            outcome, status, uri, bytes, content.ContentType?.ToString(), response.Headers.ETag?.ToString(),
            content.LastModified?.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            response.Headers.TryGetValues("Link", out var links) ? string.Join(", ", links) : null,
            RetryAfter(response.Headers.RetryAfter));
    }

    private static FetchOutcome Classify(int status) => status switch
    {
        >= 200 and < 300 => FetchOutcome.Ok,
        304 => FetchOutcome.NotModified,

        // A redirect that can't be followed: no Location, or 300, 305 and the like.
        >= 300 and < 400 => FetchOutcome.Redirect,
        404 or 410 => FetchOutcome.NotFound,
        401 or 403 or 429 or 999 => FetchOutcome.Blocked,
        >= 400 and < 500 => FetchOutcome.ClientError,

        // 5xx, and anything else unexpected.
        _ => FetchOutcome.ServerError,
    };

    /// <summary>The body, or null once it passes maxBytes: counted while streaming, whatever Content-Length said.</summary>
    private static async Task<byte[]?> ReadCapped(HttpContent content, long maxBytes, CancellationToken cancellationToken)
    {
        var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81_920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
    }

    private TimeSpan? RetryAfter(RetryConditionHeaderValue? header)
    {
        var wait = header?.Delta ?? (header?.Date is { } date ? date - _time.GetUtcNow() : null);
        return wait is { } w ? TimeSpan.FromTicks(Math.Clamp(w.Ticks, 0, _maxRetryAfter.Ticks)) : null;
    }
}
