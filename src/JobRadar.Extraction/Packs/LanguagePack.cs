using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobRadar.Extraction.Text;

namespace JobRadar.Extraction.Packs;

/// <summary>How sure a value is. The numbers are stored (migration 0004) and must not change.</summary>
public enum Confidence
{
    High = 0,
    Medium = 1,
    Low = 2,
}

/// <summary>A word or phrase that names a seniority level, as stored in a pack.</summary>
public sealed record PackAlias(string? Text, string? Level, Confidence? Confidence);

/// <summary>A word and the words it stands for, as stored in a pack.</summary>
public sealed record PackExpansion(string? Text, string? Words);

// Pack schema v1. Every member is nullable so the validator, not the deserializer, reports missing members.
// Unknown members and confidence values fail at load.
public sealed record PackDocument(
    int? SchemaVersion,
    string? Language,
    IReadOnlyList<string>? Levels,
    IReadOnlyList<PackAlias>? Aliases,
    IReadOnlyList<PackAlias>? Ladders,
    IReadOnlyList<string>? GenderTags,
    IReadOnlyList<string>? WorkplaceWords,
    IReadOnlyList<PackExpansion>? Expansions,
    IReadOnlyList<PackExpansion>? InternFields,
    IReadOnlyList<string>? LevelModifiers,
    IReadOnlyList<string>? NotLevels);

/// <summary>An alias or ladder entry as the folded word tokens a title is matched with.</summary>
public sealed record CompiledAlias(IReadOnlyList<string> Tokens, string Level, Confidence Confidence);

/// <summary>A language's title words, loaded from data rather than code.</summary>
public sealed class LanguagePack
{
    /// <summary>The seniority levels the code knows. A pack lists them in its own priority order, lowest first.</summary>
    public static readonly IReadOnlyList<string> KnownLevels =
        ["intern", "junior", "mid", "senior", "staff", "principal", "lead", "manager", "head", "director", "vp", "clevel"];

    private static readonly Lazy<LanguagePack> _english = new(() => Load(Embedded.Read("Packs.en.json")));

    private readonly Dictionary<string, int> _priority;
    private readonly List<string[]> _notLevels;

    private LanguagePack(PackDocument pack, string configVersion)
    {
        Language = pack.Language!;
        _priority = pack.Levels!.Select((level, i) => (level, i)).ToDictionary(p => p.level, p => p.i, StringComparer.Ordinal);
        Aliases = [.. pack.Aliases!.Select(Compile).OrderByDescending(a => a.Tokens.Count)];
        Ladders = pack.Ladders!.Select(Compile).ToDictionary(a => a.Tokens[0], StringComparer.Ordinal);
        GenderTags = pack.GenderTags!;
        WorkplaceWords = pack.WorkplaceWords!;
        Expansions = pack.Expansions!.ToDictionary(e => Words(e.Text!)[0], e => Words(e.Words!), StringComparer.Ordinal);
        InternFields = pack.InternFields!.ToDictionary(e => Singular(Words(e.Text!)[0]), e => Words(e.Words!)[0], StringComparer.Ordinal);
        LevelModifiers = pack.LevelModifiers!.ToHashSet(StringComparer.Ordinal);
        _notLevels = pack.NotLevels!.Select(phrase => Words(phrase).Select(Singular).ToArray()).ToList();
        ConfigVersion = configVersion;
    }

    /// <summary>The embedded English pack.</summary>
    public static LanguagePack English => _english.Value;

    public string Language { get; }

    /// <summary>Aliases, longest first so the longest match wins at each position.</summary>
    public IReadOnlyList<CompiledAlias> Aliases { get; }

    /// <summary>Level ladders by their one token; a ladder only counts as a title's last word.</summary>
    public IReadOnlyDictionary<string, CompiledAlias> Ladders { get; }

    public IReadOnlyList<string> GenderTags { get; }

    public IReadOnlyList<string> WorkplaceWords { get; }

    /// <summary>The words each abbreviation stands for, by its one token.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Expansions { get; }

    /// <summary>
    /// The job each field of work leads to, by the field without its plural "s": an "Engineering Intern" is a kind of
    /// engineer. It holds only where an intern's title names the field.
    /// </summary>
    public IReadOnlyDictionary<string, string> InternFields { get; }

    /// <summary>Levels that only modify a job ("Senior Nurse" is a nurse); the others, such as director, are part of it.</summary>
    public IReadOnlySet<string> LevelModifiers { get; }

    /// <summary>The lowercase hex SHA-256 of the pack's bytes, so results can name the rules that made them.</summary>
    public string ConfigVersion { get; }

    /// <summary>A level's priority: when several aliases match, the highest wins.</summary>
    public int Priority(string level) => _priority[level];

    /// <summary>
    /// A folded word without its plural "s": dropped from words longer than three letters unless they end in ss, us or is.
    /// Meant for comparing words, not for showing them.
    /// </summary>
    internal static string Singular(string word) =>
        word.Length > 3 && word[^1] == 's' && word[^2] is not ('s' or 'u' or 'i') ? word[..^1] : word;

    /// <summary>
    /// Which of a title's folded words are inside a phrase whose words aren't a level, such as "staff nurse" or
    /// "chief of staff". Plurals match too.
    /// </summary>
    internal bool[] InsideNotLevels(IReadOnlyList<string> words)
    {
        var inside = new bool[words.Count];
        for (var i = 0; i < words.Count; i++)
        {
            var first = Singular(words[i]);
            foreach (var phrase in _notLevels)
            {
                if (phrase[0] == first && i + phrase.Length <= words.Count && phrase.Select((word, j) => word == Singular(words[i + j])).All(same => same))
                {
                    Array.Fill(inside, true, i, phrase.Length);
                }
            }
        }

        return inside;
    }

    /// <summary>Reads and validates a pack, throwing <see cref="InvalidDataException"/> with every problem found.</summary>
    public static LanguagePack Load(byte[] json)
    {
        ArgumentNullException.ThrowIfNull(json);
        PackDocument? pack;
        try
        {
            pack = JsonSerializer.Deserialize(json, PackJsonContext.Default.PackDocument);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The language pack isn't valid: {exception.Message}", exception);
        }

        var errors = pack is null ? ["The pack is empty."] : Validate(pack);
        return errors.Count == 0
            ? new(pack!, Convert.ToHexStringLower(SHA256.HashData(json)))
            : throw new InvalidDataException($"The language pack isn't valid: {string.Join(" ", errors)}");
    }

    /// <summary>Checks a pack and reports every problem, not just the first.</summary>
    public static IReadOnlyList<string> Validate(PackDocument pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var errors = new List<string>();
        if (pack.SchemaVersion != 1)
        {
            errors.Add("schemaVersion must be 1.");
        }

        if (string.IsNullOrWhiteSpace(pack.Language))
        {
            errors.Add("language is required.");
        }

        var levels = new HashSet<string>(StringComparer.Ordinal);
        foreach (var level in Listed(pack.Levels, "levels"))
        {
            errors.Add(!KnownLevels.Contains(level) ? $"levels: '{level}' isn't a known level."
                : !levels.Add(level) ? $"levels: '{level}' is listed twice." : "");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, list) in new[] { ("aliases", pack.Aliases), ("ladders", pack.Ladders) })
        {
            foreach (var alias in Listed(list, name))
            {
                var tokens = Words(alias.Text ?? "");
                var at = $"{name}: '{alias.Text}'";
                errors.Add(tokens.Count == 0 ? $"{name}: an entry has no words."
                    : !seen.Add(string.Join(' ', tokens)) ? $"{at} is listed twice."
                    : name == "ladders" && tokens.Count != 1 ? $"{at} must be one word." : "");
                errors.Add(alias.Level is null || !levels.Contains(alias.Level) ? $"{at} names '{alias.Level}', which isn't a known level." : "");
                errors.Add(alias.Confidence is null ? $"{at} needs a confidence." : "");
            }
        }

        foreach (var (name, list) in new[] { ("genderTags", pack.GenderTags), ("workplaceWords", pack.WorkplaceWords) })
        {
            var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var word in Listed(list, name))
            {
                errors.Add(string.IsNullOrWhiteSpace(word) ? $"{name}: an entry is empty."
                    : !words.Add(word) ? $"{name}: '{word}' is listed twice." : "");
            }
        }

        var abbreviations = new HashSet<string>(StringComparer.Ordinal);
        foreach (var expansion in Listed(pack.Expansions, "expansions"))
        {
            var tokens = Words(expansion.Text ?? "");
            errors.Add(tokens.Count != 1 ? $"expansions: '{expansion.Text}' must be one word."
                : !abbreviations.Add(tokens[0]) ? $"expansions: '{expansion.Text}' is listed twice." : "");
            errors.Add(Words(expansion.Words ?? "").Count == 0 ? $"expansions: '{expansion.Text}' needs the words it stands for." : "");
        }

        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in Listed(pack.InternFields, "internFields"))
        {
            var tokens = Words(field.Text ?? "");
            errors.Add(tokens.Count != 1 ? $"internFields: '{field.Text}' must be one word."
                : !fields.Add(Singular(tokens[0])) ? $"internFields: '{field.Text}' is listed twice." : "");
            errors.Add(Words(field.Words ?? "").Count != 1 ? $"internFields: '{field.Text}' needs the one word it leads to." : "");
        }

        var modifiers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var level in Listed(pack.LevelModifiers, "levelModifiers"))
        {
            errors.Add(!levels.Contains(level) ? $"levelModifiers: '{level}' isn't a known level."
                : !modifiers.Add(level) ? $"levelModifiers: '{level}' is listed twice." : "");
        }

        var phrases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var phrase in Listed(pack.NotLevels, "notLevels"))
        {
            var tokens = Words(phrase ?? "");
            errors.Add(tokens.Count < 2 ? $"notLevels: '{phrase}' must be at least two words."
                : !phrases.Add(string.Join(' ', tokens)) ? $"notLevels: '{phrase}' is listed twice." : "");
        }

        errors.RemoveAll(e => e.Length == 0);
        return errors;

        IEnumerable<T> Listed<T>(IReadOnlyList<T>? list, string name)
        {
            if (list is not { Count: > 0 })
            {
                errors.Add($"{name} must list at least one entry.");
            }

            return list ?? [];
        }
    }

    /// <summary>The folded word and number tokens of a text, as titles and aliases are matched.</summary>
    public static IReadOnlyList<string> Words(string text)
    {
        var normalized = Normalizer.Normalize(text);
        return [.. Tokenizer.Tokenize(normalized).Where(t => t.Kind != TokenKind.Symbol)
            .Select(t => Normalizer.FoldKey(normalized.Text.Substring(t.Start, t.Length)))];
    }

    private static CompiledAlias Compile(PackAlias alias) => new(Words(alias.Text!), alias.Level!, alias.Confidence!.Value);
}

/// <summary>Confidence values as camelCase names, never as numbers.</summary>
internal sealed class ConfidenceNames() : JsonStringEnumConverter<Confidence>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    ReadCommentHandling = JsonCommentHandling.Disallow,
    Converters = [typeof(ConfidenceNames)])]
[JsonSerializable(typeof(PackDocument))]
internal sealed partial class PackJsonContext : JsonSerializerContext;
