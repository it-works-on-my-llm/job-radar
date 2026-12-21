using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace JobRadar.Sources.Http;

/// <summary>Values for a request's placeholders; any may be absent.</summary>
public sealed record PlaceholderValues(
    string? Board = null, string? Id = null, int? Page = null, int? Offset = null, string? Cursor = null, int? Limit = null);

/// <summary>A built request, or why it couldn't be built.</summary>
public sealed record BuildResult(HttpRequestMessage? Request, string? Error);

/// <summary>Turns a definition's request spec into an HttpRequestMessage. Never throws on input.</summary>
public static partial class RequestBuilder
{
    /// <summary>An honest User-Agent naming the project, with the version minus any +commit suffix.</summary>
    public static string UserAgent { get; } =
        $"JobRadar/{(typeof(RequestBuilder).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0]} (+https://github.com/it-works-on-my-llm/job-radar)";

    public static BuildResult Build(CompiledDefinition definition, RequestSpec request, PlaceholderValues values)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(values);
        if (values.Board is { } board && !BoardKeyMatches(definition.Definition.Board?.KeyFormat, board))
        {
            return Fail($"The board key doesn't match the {definition.Definition.Board?.KeyFormat} format.");
        }

        var missing = new List<string>();
        var url = new StringBuilder(Substitute(request.UrlTemplate ?? "", values, missing, encode: true));
        var path = url.ToString().Split(['?', '#'])[0];
        if (path.Split('/').Any(s => s.Replace("%2E", ".", StringComparison.OrdinalIgnoreCase) is "." or ".."))
        {
            return Fail("The URL can't contain . or .. path segments.");
        }

        var separator = url.ToString().Contains('?', StringComparison.Ordinal) ? '&' : '?';
        foreach (var (name, value) in request.Query ?? new Dictionary<string, string>())
        {
            url.Append(separator).Append(Uri.EscapeDataString(name)).Append('=').Append(Uri.EscapeDataString(Substitute(value, values, missing, encode: false)));
            separator = '&';
        }

        if (missing.Count > 0)
        {
            return Fail($"No value for {string.Join(", ", missing.Distinct().Select(m => $"{{{m}}}"))}.");
        }

        // Recheck the final URL; the validator only saw the template.
        if (!Uri.TryCreate(url.ToString(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0)
        {
            return Fail("The URL must be absolute https with no user info.");
        }

        if (!IsAllowed(definition, uri))
        {
            return Fail($"Host {uri.IdnHost} isn't in hosts.");
        }

        return new(CreateMessage(request, uri), null);
    }

    /// <summary>
    /// A request to a next-page URL taken from a response, with the same allowed-URL check, the
    /// definition's allowlisted headers and the same User-Agent.
    /// </summary>
    public static BuildResult BuildFromUrl(CompiledDefinition definition, RequestSpec request, Uri url)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(url);
        return IsAllowed(definition, url) ? new(CreateMessage(request, url), null) : Fail($"Next URL host {url.IdnHost} isn't an allowed https host.");
    }

    private static HttpRequestMessage CreateMessage(RequestSpec request, Uri uri)
    {
        var message = new HttpRequestMessage(request.Method == RequestMethod.Post ? HttpMethod.Post : HttpMethod.Get, uri);
        foreach (var (name, value) in request.Headers ?? new Dictionary<string, string>())
        {
            // Content-Type describes a body, which only POST has (set below); nothing else is ever added.
            if (name.Equals("Accept", StringComparison.OrdinalIgnoreCase) || name.Equals("Accept-Language", StringComparison.OrdinalIgnoreCase))
            {
                message.Headers.TryAddWithoutValidation(name, value);
            }
        }

        message.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        // The body is sent unchanged: placeholders in bodies come with Workday in v0.2.0.
        if (request.Method == RequestMethod.Post && request.Body is { } body)
        {
            message.Content = new StringContent(body.GetRawText(), Encoding.UTF8, "application/json");
        }

        return message;
    }

    /// <summary>An absolute https URL with no user info whose host is on the definition's list (exact).</summary>
    internal static bool IsAllowed(CompiledDefinition definition, Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 &&
        (definition.Definition.Hosts ?? []).Contains(uri.IdnHost, StringComparer.Ordinal);

    /// <summary>The longest slug board key a request is built for.</summary>
    internal const int MaxSlugKeyLength = 64;

    /// <summary>Whether a board key fits its definition's key format; the one rule for requests and for adding boards.</summary>
    internal static bool BoardKeyMatches(KeyFormat? format, string key) => format switch
    {
        KeyFormat.Slug => key.Length <= MaxSlugKeyLength && Slug().IsMatch(key),
        KeyFormat.Numeric => Numeric().IsMatch(key),
        _ => false,
    };

    private static string Substitute(string text, PlaceholderValues values, List<string> missing, bool encode) =>
        Placeholder().Replace(text, m =>
        {
            var value = m.Groups[1].Value switch
            {
                "board" => values.Board,
                "id" => values.Id,
                "page" => values.Page?.ToString(CultureInfo.InvariantCulture),
                "offset" => values.Offset?.ToString(CultureInfo.InvariantCulture),
                "cursor" => values.Cursor,
                "limit" => values.Limit?.ToString(CultureInfo.InvariantCulture),
                _ => null,
            };
            if (value is null)
            {
                missing.Add(m.Groups[1].Value);
                return "";
            }

            return encode ? Uri.EscapeDataString(value) : value;
        });

    private static BuildResult Fail(string error) => new(null, error);

    [GeneratedRegex(@"\A[a-z0-9]+(-[a-z0-9]+)*\z")]
    private static partial Regex Slug();

    [GeneratedRegex(@"\A[0-9]{1,20}\z")]
    private static partial Regex Numeric();

    [GeneratedRegex(@"\{([^{}]*)\}")]
    private static partial Regex Placeholder();
}
