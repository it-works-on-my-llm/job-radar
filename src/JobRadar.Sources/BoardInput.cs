using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;
using JobRadar.Sources.Http;

namespace JobRadar.Sources;

/// <summary>A board to add (its definition and key), or the reason the input isn't one.</summary>
public sealed record BoardInputResult(string? DefinitionId, string? BoardKey, string? Reason)
{
    [MemberNotNullWhen(true, nameof(DefinitionId), nameof(BoardKey))]
    [MemberNotNullWhen(false, nameof(Reason))]
    public bool IsBoard => Reason is null;
}

/// <summary>
/// Turns what someone pasted into a board. An address must be http or https on one of a definition's board-page or
/// list hosts, with the path of its discovery pattern or list URL template (one trailing slash, any query and any
/// fragment allowed); the board is the {board} segment. A bare key needs its definition id. Keys are lowercased, and
/// must then fit the definition's key format, the same rule requests are built with.
/// </summary>
public static partial class BoardInput
{
    public const int MaxInputLength = 2_000;

    public const string NotABoardAddress = "That isn't a Greenhouse, Lever or Ashby board address.";

    private const string BoardPlaceholder = "{board}";

    private static readonly Lazy<IReadOnlyDictionary<string, CompiledDefinition>> _builtIns = new(BuiltInDefinitions.Load);

    /// <summary>Parses against the built-in definitions.</summary>
    public static BoardInputResult Parse(string text, string? definitionId = null) => Parse(text, definitionId, _builtIns.Value);

    public static BoardInputResult Parse(string text, string? definitionId, IReadOnlyDictionary<string, CompiledDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(definitions);
        var input = text.Trim();
        if (input.Length == 0)
        {
            return Fail("Paste a board address or key.");
        }

        if (input.Length > MaxInputLength)
        {
            return Fail("That's too long to be a board address or key.");
        }

        // A key never has a colon or a slash, so anything with one is read as an address.
        if (input.Contains(':', StringComparison.Ordinal) || input.Contains('/', StringComparison.Ordinal))
        {
            return FromAddress(input, definitionId, definitions);
        }

        if (definitionId is null)
        {
            return Fail("Choose the board type for this key.");
        }

        return definitions.TryGetValue(definitionId, out var definition) ? FromKey(definition, input) : Fail("That board type isn't known.");
    }

    private static BoardInputResult FromAddress(string input, string? definitionId, IReadOnlyDictionary<string, CompiledDefinition> definitions)
    {
        if (Scheme().Match(input) is not { Success: true } scheme)
        {
            return Fail(NotABoardAddress);
        }

        if (!scheme.Groups[1].Value.Equals("https", StringComparison.OrdinalIgnoreCase) && !scheme.Groups[1].Value.Equals("http", StringComparison.OrdinalIgnoreCase))
        {
            return Fail("Only http and https board addresses work.");
        }

        // The raw text is checked before Uri parses it, since Uri drops an empty user info and resolves . and .. segments.
        var rest = input[scheme.Length..];
        if (!rest.StartsWith("//", StringComparison.Ordinal) || rest.Any(c => c == '\\' || char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            return Fail(NotABoardAddress);
        }

        var authorityEnd = rest.IndexOfAny(['/', '?', '#'], 2);
        var authority = authorityEnd < 0 ? rest[2..] : rest[2..authorityEnd];
        if (authority.Contains('@', StringComparison.Ordinal))
        {
            return Fail("A board address can't contain a user name or password.");
        }

        var path = authorityEnd < 0 ? "" : rest[authorityEnd..].Split('?', '#')[0];
        var segments = path.Split('/').Skip(1).ToList();
        if (segments.Any(s => Uri.UnescapeDataString(s) is "." or ".."))
        {
            return Fail("A board address can't contain . or .. in its path.");
        }

        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || !uri.IsDefaultPort)
        {
            return Fail(NotABoardAddress);
        }

        if (segments is [.. var head, ""])
        {
            segments = head;
        }

        CompiledDefinition? hostMatch = null;
        foreach (var definition in definitions.Values.OrderBy(d => d.Definition.Id, StringComparer.Ordinal))
        {
            foreach (var template in Templates(definition.Definition))
            {
                if (!template.Host.Equals(uri.IdnHost, StringComparison.Ordinal))
                {
                    continue;
                }

                hostMatch ??= definition;
                if (MatchPath(template.Segments, segments) is { } key)
                {
                    return FromMatch(definition, key, definitionId, definitions);
                }
            }
        }

        return Fail(hostMatch is null ? NotABoardAddress : $"That {hostMatch.Definition.Name} address doesn't point to a board.");
    }

    private static BoardInputResult FromMatch(CompiledDefinition definition, string key, string? definitionId, IReadOnlyDictionary<string, CompiledDefinition> definitions)
    {
        if (definitionId is not null && definitionId != definition.Definition.Id)
        {
            return definitions.TryGetValue(definitionId, out var chosen)
                ? Fail($"That address is a {definition.Definition.Name} board, not {chosen.Definition.Name}.")
                : Fail("That board type isn't known.");
        }

        return FromKey(definition, key);
    }

    // ASCII only before lowercasing, so a character like the Kelvin sign can't lowercase into an ASCII letter.
    private static BoardInputResult FromKey(CompiledDefinition definition, string key)
    {
        var format = definition.Definition.Board?.KeyFormat;
        if (format == KeyFormat.Slug && key.Length > RequestBuilder.MaxSlugKeyLength)
        {
            return Fail($"A board key can be at most {RequestBuilder.MaxSlugKeyLength} characters.");
        }

        var lower = Ascii.IsValid(key) ? key.ToLowerInvariant() : null;
        if (lower is null || !RequestBuilder.BoardKeyMatches(format, lower))
        {
            return Fail(format == KeyFormat.Numeric
                ? "A board key can only contain digits."
                : "A board key can only contain letters, digits and single hyphens between them.");
        }

        return new(definition.Definition.Id, lower, null);
    }

    /// <summary>The board key when the path has the template's segments, literal ones in any case; otherwise null.</summary>
    private static string? MatchPath(string[] template, List<string> path)
    {
        if (template.Length != path.Count)
        {
            return null;
        }

        string? key = null;
        for (var i = 0; i < template.Length; i++)
        {
            if (template[i] == BoardPlaceholder)
            {
                key = path[i];
            }
            else if (!template[i].Equals(path[i], StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return key;
    }

    /// <summary>The discovery patterns and list URL template with exactly one {board} segment and no other placeholder.</summary>
    private static IEnumerable<(string Host, string[] Segments)> Templates(SourceDefinition definition)
    {
        foreach (var template in (definition.Discovery?.UrlPatterns ?? []).Append(definition.List?.Request?.UrlTemplate))
        {
            if (template is null || !template.StartsWith("https://", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = template["https://".Length..].Split('/');
            var segments = parts[1..];
            if (segments.Count(s => s == BoardPlaceholder) == 1 && segments.All(s => s == BoardPlaceholder || !s.Contains('{', StringComparison.Ordinal)))
            {
                yield return (parts[0], segments);
            }
        }
    }

    private static BoardInputResult Fail(string reason) => new(null, null, reason);

    [GeneratedRegex(@"\A([A-Za-z][A-Za-z0-9+.\-]*):")]
    private static partial Regex Scheme();
}
