using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Titles;

namespace JobRadar.Rating;

// Profile document, format 1: what someone is looking for. Every member but schemaVersion is optional, and an empty
// list or a missing member means "not set". Unknown members fail at load.
public sealed record ProfileDocument(
    int? SchemaVersion,
    IReadOnlyList<string?>? Titles = null,
    IReadOnlyList<string?>? AvoidTitles = null,
    LevelRange? Levels = null,
    IReadOnlyList<string?>? WorkModes = null,
    IReadOnlyList<string?>? Places = null,
    MinimumPay? Pay = null);

/// <summary>The lowest and highest level wanted; without one of them, the range has no end on that side.</summary>
public sealed record LevelRange(string? From, string? To);

/// <summary>The least pay wanted: an amount per year, month, week, day or hour, in one currency.</summary>
public sealed record MinimumPay(decimal? Minimum, string? Currency, string? Period);

/// <summary>Loads and validates profile documents.</summary>
public static class Profile
{
    public const int MaxTitles = 20;
    public const int MaxAvoidTitles = 50;
    public const int MaxPlaces = 20;
    public const int MaxLength = 100;

    /// <summary>The one problem <see cref="TryLoadStored"/> gives for a profile that a newer version of the app wrote.</summary>
    public const string NewerVersionText = "It was saved by a newer version of Job Radar.";

    /// <summary>The levels a profile can name, lowest first.</summary>
    public static readonly IReadOnlyList<string> Levels = ["intern", "junior", "mid", "senior", "lead", "director", "vp", "executive"];

    /// <summary>The work modes a profile can name.</summary>
    public static readonly IReadOnlyList<string> WorkModes = ["remote", "hybrid", "onsite"];

    /// <summary>
    /// Reads and validates a profile. When it isn't valid, returns false with one entry per problem, each starting with
    /// its JSON Pointer; a document that can't be parsed has just the parser's.
    /// </summary>
    public static bool TryLoad(byte[] json, [NotNullWhen(true)] out ProfileDocument? document, out IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(json);
        document = null;
        if (json.Length > RuleSet.MaxBytes)
        {
            errors = ["The profile is larger than 1 MB."];
            return false;
        }

        try
        {
            var read = JsonSerializer.Deserialize(json, ProfileJsonContext.Default.ProfileDocument);
            errors = read is null ? ["The profile is empty."] : Validate(read);
            document = errors.Count == 0 ? read : null;
            return document is not null;
        }
        catch (JsonException exception)
        {
            errors = [exception.Message];
            return false;
        }
    }

    /// <summary>Reads a stored profile as <see cref="TryLoad"/> does, but says so when a newer version of the app wrote it.</summary>
    public static bool TryLoadStored(string json, [NotNullWhen(true)] out ProfileDocument? document, out IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (TryLoad(Encoding.UTF8.GetBytes(json), out document, out errors))
        {
            return true;
        }

        try
        {
            using var stored = JsonDocument.Parse(json);
            if (stored.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("schemaVersion", out var version)
                && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var number) && number > 1)
            {
                errors = [NewerVersionText];
            }
        }
        catch (JsonException)
        {
            // The parser's own message is already in the errors.
        }

        return false;
    }

    /// <summary>Whether nothing is set, so no rule that uses the profile excludes a posting or takes points from it.</summary>
    public static bool IsEmpty(ProfileDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document is { Levels: null or { From: null, To: null }, Pay: null }
            && new[] { document.Titles, document.AvoidTitles, document.WorkModes, document.Places }.All(list => list is not { Count: > 0 });
    }

    /// <summary>The profile as JSON text, leaving out what isn't set.</summary>
    public static string Encode(ProfileDocument document) => JsonSerializer.Serialize(document, ProfileJsonContext.Default.ProfileDocument);

    /// <summary>Checks a profile and reports every problem, each starting with its JSON Pointer: "/titles/2: ...".</summary>
    public static IReadOnlyList<string> Validate(ProfileDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var errors = new List<string>();
        void Add(string at, string message) => errors.Add($"{at}: {message}");

        if (document.SchemaVersion != 1)
        {
            Add("/schemaVersion", "must be 1.");
        }

        CheckTexts("/titles", document.Titles, MaxTitles, "titles", Add);
        CheckTexts("/avoidTitles", document.AvoidTitles, MaxAvoidTitles, "titles", Add);
        CheckTexts("/places", document.Places, MaxPlaces, "places", Add);
        for (var i = 0; i < (document.Titles?.Count ?? 0); i++)
        {
            // Such a title would never match, so with nothing else wanted it would exclude every posting.
            if (document.Titles?[i] is { } title && WordsOf(title).Count > 0 && new TitleMatcher([title]).Match(title).Fit == TitleFit.None)
            {
                Add($"/titles/{i}", "doesn't name a job.");
            }
        }

        for (var i = 0; i < (document.Places?.Count ?? 0); i++)
        {
            // "Anywhere" fits no location, so it would exclude every on-site posting.
            if (document.Places?[i] is { } place && WordsOf(place).Count > 0 && !Place.Wanted(place).NamesAnything)
            {
                Add($"/places/{i}", "doesn't name a place.");
            }
        }

        if (document.Levels is { } levels)
        {
            CheckName("/levels/from", levels.From, Levels, Add);
            CheckName("/levels/to", levels.To, Levels, Add);
            if (levels is { From: { } from, To: { } to } && Levels.Contains(from) && Levels.Contains(to) && Step(from) > Step(to))
            {
                Add("/levels/from", $"\"{from}\" is above \"{to}\".");
            }
        }

        var modes = document.WorkModes ?? [];
        for (var i = 0; i < modes.Count; i++)
        {
            CheckName($"/workModes/{i}", modes[i] ?? "", WorkModes, Add);
            if (modes.Take(i).Contains(modes[i]))
            {
                Add($"/workModes/{i}", $"\"{modes[i]}\" is listed twice.");
            }
        }

        if (document.Pay is { } pay)
        {
            if (pay.Minimum is not > 0m)
            {
                Add("/pay/minimum", "must be more than 0.");
            }

            if (!RuleSet.IsCurrency(pay.Currency))
            {
                Add("/pay/currency", RuleSet.CurrencyMessage);
            }

            if (Scorer.PerYear(pay.Period) is null)
            {
                Add("/pay/period", "must be year, month, week, day or hour.");
            }
        }

        return errors;
    }

    /// <summary>A level's step, from 0 for an intern to 7 for an executive.</summary>
    internal static int Step(string level) => Levels.ToList().IndexOf(level);

    /// <summary>A text's folded words, split at slashes and hyphens too: "Winston-Salem" is two.</summary>
    internal static IReadOnlyList<string> WordsOf(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return [.. LanguagePack.Words(text).SelectMany(word => word.Split(['/', '-'], StringSplitOptions.RemoveEmptyEntries))];
    }

    private static void CheckName(string at, string? name, IReadOnlyList<string> known, Action<string, string> add)
    {
        if (name is not null && !known.Contains(name))
        {
            add(at, $"must be one of {string.Join(", ", known)}.");
        }
    }

    private static void CheckTexts(string at, IReadOnlyList<string?>? texts, int limit, string what, Action<string, string> add)
    {
        if (texts?.Count > limit)
        {
            add(at, $"has {texts.Count} {what}; the limit is {limit}.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < (texts?.Count ?? 0); i++)
        {
            var text = texts?[i] ?? "";
            var words = WordsOf(text);
            if (words.Count == 0)
            {
                add($"{at}/{i}", "is blank.");
            }
            else if (!seen.Add(string.Join(' ', words)))
            {
                add($"{at}/{i}", $"\"{text}\" is listed twice.");
            }

            if (text.Length > MaxLength)
            {
                add($"{at}/{i}", $"has {text.Length} characters; the limit is {MaxLength}.");
            }
        }
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    ReadCommentHandling = JsonCommentHandling.Disallow)]
[JsonSerializable(typeof(ProfileDocument))]
internal sealed partial class ProfileJsonContext : JsonSerializerContext;
