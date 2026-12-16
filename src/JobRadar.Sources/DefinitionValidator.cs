using System.Globalization;
using System.Text.RegularExpressions;
using JobRadar.Sources.Transforms;

namespace JobRadar.Sources;

/// <summary>The engine's own limits; a definition may ask for less, never more.</summary>
public static class EngineLimits
{
    public const string EngineVersion = "0.1.0";
    public const int MaxPages = 50;
    public const int MaxRecords = 10_000;
    public const long MaxBytes = 20 * 1024 * 1024;
    public const int TimeoutSeconds = 60;
    public const double MaxRps = 5;
    public const int MaxMatchPatternLength = 200;
}

/// <summary>Checks a definition's structure and reports every error, not just the first.</summary>
public static partial class DefinitionValidator
{
    private static readonly HashSet<string> _placeholders = ["board", "id", "page", "offset", "cursor", "limit"];
    private static readonly HashSet<string> _headers = new(["Accept", "Accept-Language", "Content-Type"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> _targets = [.. Enum.GetNames<FieldTarget>().Select(JsonNamingCamel)];
    private static readonly string[] _requiredTargets = ["sourceJobId", "title", "listingUrl"];

    public static IReadOnlyList<DefinitionError> Validate(SourceDefinition d)
    {
        ArgumentNullException.ThrowIfNull(d);
        var errors = new List<DefinitionError>();
        void Error(string at, string message) => errors.Add(new(at, message));
        void Require(object? value, string at)
        {
            if (value is null || value is string { Length: 0 })
            {
                Error(at, "Required.");
            }
        }

        if (d.FormatVersion != 1)
        {
            Error("/formatVersion", "Only format version 1 is supported.");
        }

        Check(d.Id is not null && Slug().IsMatch(d.Id), "/id", "Must be a lowercase slug.");
        Require(d.Name, "/name");
        Require(d.Credit, "/credit");
        Check(d.DefinitionVersion is not null && CalVer().IsMatch(d.DefinitionVersion), "/definitionVersion", "Must be CalVer YYYY.MM.N.");
        Check(d.MinEngineVersion is not null && SemVer().IsMatch(d.MinEngineVersion), "/minEngineVersion", "Must be SemVer.");
        if (d.MinEngineVersion is not null && SemVer().IsMatch(d.MinEngineVersion) && Version.Parse(d.MinEngineVersion) > Version.Parse(EngineLimits.EngineVersion))
        {
            Error("/minEngineVersion", $"Needs engine {d.MinEngineVersion}; this is {EngineLimits.EngineVersion}.");
        }

        var hosts = d.Hosts ?? [];
        Check(hosts.Count > 0, "/hosts", "List at least one host.");
        for (var i = 0; i < hosts.Count; i++)
        {
            var host = hosts[i];
            if (Uri.CheckHostName(host) != UriHostNameType.Dns || host.Any(char.IsUpper))
            {
                Error($"/hosts/{i}", "Must be an exact lowercase hostname.");
            }
            else if (!host.Contains('.', StringComparison.Ordinal) || host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal))
            {
                Error($"/hosts/{i}", "Must be a public hostname.");
            }
        }

        Require(d.Politeness, "/politeness");
        if (d.Politeness is { } p)
        {
            Check(p.InitialRps is > 0 && p.MaxRps is <= EngineLimits.MaxRps && p.InitialRps <= p.MaxRps, "/politeness", $"Needs 0 < initialRps <= maxRps <= {EngineLimits.MaxRps}.");
        }

        Require(d.Limits, "/limits");
        if (d.Limits is { } l)
        {
            Check(l.MaxPages is > 0 and <= EngineLimits.MaxPages, "/limits/maxPages", $"Must be 1 to {EngineLimits.MaxPages}.");
            Check(l.MaxRecords is > 0 and <= EngineLimits.MaxRecords, "/limits/maxRecords", $"Must be 1 to {EngineLimits.MaxRecords}.");
            Check(l.MaxBytes is > 0 and <= EngineLimits.MaxBytes, "/limits/maxBytes", $"Must be 1 to {EngineLimits.MaxBytes}.");
            Check(l.TimeoutSeconds is > 0 and <= EngineLimits.TimeoutSeconds, "/limits/timeoutSeconds", $"Must be 1 to {EngineLimits.TimeoutSeconds}.");
        }

        Require(d.Board?.KeyFormat, "/board/keyFormat");
        var patterns = d.Discovery?.UrlPatterns ?? [];
        Check(patterns.Count > 0, "/discovery/urlPatterns", "List at least one URL template.");
        for (var i = 0; i < patterns.Count; i++)
        {
            Template(patterns[i], $"/discovery/urlPatterns/{i}");
        }

        Require(d.List, "/list");
        if (d.List is { } list)
        {
            Request(list.Request, "/list/request");
            Require(list.Format, "/list/format");
            Path(list.Records, "/list/records", required: true);
            Require(list.Pagination?.Style, "/list/pagination/style");
            if (list.Pagination is { Style: { } style } pg)
            {
                Check(style is PaginationStyle.None or PaginationStyle.LinkHeader or PaginationStyle.NextUrl or PaginationStyle.NextLink || pg.Param is { Length: > 0 }, "/list/pagination/param", $"Required for {style}.");
                Check(style != PaginationStyle.Offset || pg.PageSize is > 0, "/list/pagination/pageSize", "Required for offset.");
                Check(style is not (PaginationStyle.Cursor or PaginationStyle.NextUrl or PaginationStyle.NextLink) || pg.NextPath is { Length: > 0 }, "/list/pagination/nextPath", $"Required for {style}.");
                Path(pg.NextPath, "/list/pagination/nextPath", required: false);
            }
        }

        if (d.Detail is { } detail)
        {
            Request(detail.Request, "/detail/request");
            Check(detail.Request?.UrlTemplate?.Contains("{id}", StringComparison.Ordinal) == true, "/detail/request/urlTemplate", "Must contain {id}.");
            Require(detail.When, "/detail/when");
        }

        var fields = d.Fields ?? new Dictionary<string, FieldMapping>();
        foreach (var target in _requiredTargets.Where(t => !fields.ContainsKey(t)))
        {
            Error($"/fields/{target}", "Required.");
        }

        foreach (var (target, mapping) in fields)
        {
            var at = $"/fields/{target}";
            Check(_targets.Contains(target), at, "Not a known field.");
            if ((mapping.Path is null) == (mapping.Paths is null))
            {
                Error(at, "Set exactly one of path and paths.");
            }

            Path(mapping.Path, $"{at}/path", required: false);
            var paths = mapping.Paths ?? [];
            Check(mapping.Paths is not { Count: 0 }, $"{at}/paths", "Required.");
            for (var i = 0; i < paths.Count; i++)
            {
                Path(paths[i], $"{at}/paths/{i}", required: true);
            }

            var transforms = mapping.Transforms ?? [];
            for (var i = 0; i < transforms.Count; i++)
            {
                var t = transforms[i];
                Require(t.Op, $"{at}/transforms/{i}/op");
                Check(t.Op is not (TransformName.Join or TransformName.Prefix or TransformName.Match) || t.Arg is { Length: > 0 }, $"{at}/transforms/{i}/arg", "Required.");
                Check(t.Op != TransformName.Match || t.Arg is not { Length: > EngineLimits.MaxMatchPatternLength }, $"{at}/transforms/{i}/arg", $"At most {EngineLimits.MaxMatchPatternLength} characters.");
                if (t is { Op: TransformName.Match, Arg: { Length: > 0 and <= EngineLimits.MaxMatchPatternLength } pattern })
                {
                    MatchPattern(pattern, $"{at}/transforms/{i}/arg", errors);
                }
                Check(t.Op != TransformName.Map || t.Map is { Count: > 0 }, $"{at}/transforms/{i}/map", "Required.");
            }
        }

        Require(d.Health?.ExpectNonEmpty, "/health/expectNonEmpty");
        var healthFields = d.Health?.RequiredFields ?? [];
        for (var i = 0; i < healthFields.Count; i++)
        {
            Check(fields.ContainsKey(healthFields[i]), $"/health/requiredFields/{i}", "Not a mapped field.");
        }

        return errors;

        void Check(bool ok, string at, string message)
        {
            if (!ok)
            {
                Error(at, message);
            }
        }

        void Request(RequestSpec? request, string at)
        {
            Require(request, at);
            if (request is null)
            {
                return;
            }

            Require(request.Method, $"{at}/method");
            Template(request.UrlTemplate, $"{at}/urlTemplate");
            foreach (var (name, value) in request.Query ?? new Dictionary<string, string>())
            {
                Placeholders(value, $"{at}/query/{name}");
            }

            foreach (var (name, value) in request.Headers ?? new Dictionary<string, string>())
            {
                Check(!value.Any(char.IsControl), $"{at}/headers/{name}", "Header values can't contain control characters.");
                if (IsCredentialHeader(name))
                {
                    Error($"{at}/headers/{name}", "Credential headers are never allowed.");
                }
                else
                {
                    Check(_headers.Contains(name), $"{at}/headers/{name}", "Only Accept, Accept-Language and Content-Type are allowed.");
                }
            }

            Check(request.Body is null || request.Method == RequestMethod.Post, $"{at}/body", "Only POST requests have a body.");
        }

        void Path(string? path, string at, bool required)
        {
            if (required)
            {
                Require(path, at);
            }

            if (!string.IsNullOrEmpty(path) && !JsonPath.TryParse(path, out _, out var pathError) && pathError is { Message: var message, Position: var position })
            {
                Error(at, $"{message} Position {position}.");
            }
        }

        void Template(string? template, string at)
        {
            Require(template, at);
            if (string.IsNullOrEmpty(template) || !Placeholders(template, at))
            {
                return;
            }

            var url = PlaceholderPattern().Replace(template, "x");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                Error(at, "Must be an absolute https URL.");
            }
            else if (uri.UserInfo.Length > 0)
            {
                Error(at, "Must not contain user info.");
            }
            else if (!hosts.Contains(uri.IdnHost))
            {
                Error(at, $"Host {uri.IdnHost} isn't in hosts.");
            }
        }

        bool Placeholders(string text, string at)
        {
            var unknown = PlaceholderPattern().Matches(text).Select(m => m.Groups[1].Value).Where(n => !_placeholders.Contains(n)).ToList();
            foreach (var name in unknown)
            {
                Error(at, $"Unknown placeholder {{{name}}}.");
            }

            return unknown.Count == 0;
        }
    }

    private static void MatchPattern(string pattern, string at, List<DefinitionError> errors)
    {
        try
        {
            _ = TransformPipeline.CompileMatch(pattern);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            errors.Add(new(at, e.Message));
        }
    }

    private static bool IsCredentialHeader(string name) =>
        name.Equals("Cookie", StringComparison.OrdinalIgnoreCase) || name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith("-api-key", StringComparison.OrdinalIgnoreCase);

    private static string JsonNamingCamel(string name) => char.ToLower(name[0], CultureInfo.InvariantCulture) + name[1..];

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex Slug();

    [GeneratedRegex(@"^\d{4}\.(0[1-9]|1[0-2])\.\d+$")]
    private static partial Regex CalVer();

    [GeneratedRegex(@"^\d+\.\d+\.\d+$")]
    private static partial Regex SemVer();

    [GeneratedRegex(@"\{([^{}]*)\}")]
    private static partial Regex PlaceholderPattern();
}
