using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobRadar.Extraction.Text;

namespace JobRadar.Rating;

// Defaults/places.json, format 1. Every member is nullable so the validator reports what's missing.
public sealed record PlacesDocument(
    int? SchemaVersion,
    IReadOnlyList<PlaceRegions?>? Regions,
    IReadOnlyDictionary<string, string>? ShortNames,
    IReadOnlyList<string?>? Cities,
    IReadOnlyList<string?>? Countries,
    IReadOnlyList<string?>? NotPlaces,
    IReadOnlyList<string?>? AreaWords);

/// <summary>A country's states or provinces, by the two-letter code that stands for each.</summary>
public sealed record PlaceRegions(string? Country, IReadOnlyDictionary<string, string>? Codes);

/// <summary>
/// The place names the app knows: states and provinces with their codes, countries, short names with the cities they stand
/// for, phrases such as "worldwide" that name no place, and words such as "greater" that only widen one. Georgia is only
/// listed as the state, since a posting's "Georgia" can't tell which.
/// </summary>
public sealed class PlaceNames
{
    private static readonly Lazy<PlaceNames> _default = new(() => Load(Read()));

    // Known names by their first word, longest first, so "New York" is found before anything it contains.
    private readonly FrozenDictionary<string, List<PlaceItem>> _names;
    private readonly FrozenDictionary<string, PlaceItem> _codes;
    private readonly FrozenDictionary<string, PlaceItem> _shortNames;
    private readonly List<List<string>> _areaWords;

    private PlaceNames(PlacesDocument document)
    {
        var regions = (document.Regions ?? []).SelectMany(r => (r?.Codes ?? new Dictionary<string, string>())
            .Select(c => (Code: c.Key, Item: new PlaceItem(PlaceKind.Region, Words(c.Value), Key(r?.Country ?? ""))))).ToList();
        var countries = (document.Countries ?? []).OfType<string>().Select(name => new PlaceItem(PlaceKind.Country, Words(name), Key(name))).ToList();
        var cities = (document.Cities ?? []).OfType<string>().Select(name => new PlaceItem(PlaceKind.City, Words(name), null));
        var phrases = (document.NotPlaces ?? []).OfType<string>().Select(phrase => new PlaceItem(PlaceKind.NoPlace, Words(phrase), null));
        var known = regions.ConvertAll(r => r.Item).Concat(countries).Concat(cities).ToDictionary(item => string.Join(' ', item.Words), StringComparer.Ordinal);
        _codes = regions.ToFrozenDictionary(r => r.Code, r => r.Item, StringComparer.Ordinal);
        _shortNames = (document.ShortNames ?? new Dictionary<string, string>()).ToFrozenDictionary(s => s.Key, s => known[Key(s.Value)], StringComparer.Ordinal);
        _areaWords = [.. (document.AreaWords ?? []).OfType<string>().Select(Words).OrderByDescending(words => words.Count)];
        _names = known.Values.Concat(phrases).GroupBy(item => item.Words[0], StringComparer.Ordinal)
            .ToFrozenDictionary(group => group.Key, group => group.OrderByDescending(item => item.Words.Count).ToList(), StringComparer.Ordinal);
    }

    /// <summary>The embedded names.</summary>
    public static PlaceNames Default => _default.Value;

    /// <summary>Reads and validates place names, throwing <see cref="InvalidDataException"/> with every problem found.</summary>
    public static PlaceNames Load(byte[] json)
    {
        ArgumentNullException.ThrowIfNull(json);
        PlacesDocument? document;
        try
        {
            document = JsonSerializer.Deserialize(json, PlacesJsonContext.Default.PlacesDocument);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The place names aren't valid: {exception.Message}", exception);
        }

        var errors = document is null ? ["The file is empty."] : Validate(document);
        return document is not null && errors.Count == 0 ? new(document) : throw new InvalidDataException($"The place names aren't valid: {string.Join(" ", errors)}");
    }

    /// <summary>
    /// A piece of a location as the names it has and the words between them. A code counts only in capitals, so "OR" is
    /// Oregon and "or" isn't. In a <paramref name="wanted"/> place it must also be the whole piece, but the
    /// <paramref name="last"/> piece's last word can be one in any case, and so can a piece that's only "la".
    /// </summary>
    internal List<PlaceItem> Parse(string piece, bool wanted = false, bool last = false)
    {
        var raw = WithoutAreaWords(RawWords(piece));
        var words = raw.ConvertAll(Key);
        var capitals = !wanted || (raw is [var only] && IsCode(only));
        var codeLast = wanted && (last || (words is [var word] && IsShared(word)));
        var items = new List<PlaceItem>();
        for (var i = 0; i < raw.Count;)
        {
            var item = Named(words, i, PlaceKind.NoPlace) ?? Counted(words, i);
            if (item is null && (_codes.TryGetValue(raw[i], out var code) && capitals || codeLast && i == raw.Count - 1 && _codes.TryGetValue(raw[i].ToUpperInvariant(), out code)))
            {
                items.Add(IsShared(words[i]) ? code with { Or = _shortNames[words[i]] } : code);
                i++;
                continue;
            }

            if (item is null && !IsShared(words[i]) && _shortNames.TryGetValue(words[i], out var full))
            {
                items.Add(full);
                i++;
                continue;
            }

            item ??= Named(words, i, null) ?? new(PlaceKind.Word, [words[i]], null);
            items.Add(item);
            i += item.Words.Count;
        }

        return items;
    }

    /// <summary>Whether a word of a hyphenated name is a code or a short country name in capitals, as in "US-OH-Columbus".</summary>
    internal bool IsCode(string word) => _codes.ContainsKey(word) || (word.All(char.IsAsciiLetterUpper) && _shortNames.ContainsKey(word.ToLowerInvariant()));

    // "LA" is a code and a short name, so it counts only where a code would: the "La" of "La Crosse" is neither.
    private bool IsShared(string word) => _shortNames.ContainsKey(word) && _codes.ContainsKey(word.ToUpperInvariant());

    // "Greater Columbus" is Columbus. "Bay area" goes only after another word, as it's a name when it stands alone.
    private List<string> WithoutAreaWords(List<string> raw)
    {
        var words = raw.ConvertAll(Key);
        var kept = new List<string>();
        for (var i = 0; i < raw.Count;)
        {
            var skip = _areaWords.Find(phrase => (phrase.Count == 1 || kept.Count > 0) && words.Skip(i).Take(phrase.Count).SequenceEqual(phrase));
            if (skip is null)
            {
                kept.Add(raw[i]);
            }

            i += skip?.Count ?? 1;
        }

        return kept;
    }

    private PlaceItem? Named(List<string> words, int at, PlaceKind? kind) =>
        _names.GetValueOrDefault(words[at])?.Find(item => (kind is null || item.Kind == kind)
            && at + item.Words.Count <= words.Count && item.Words.Select((word, i) => word == words[at + i]).All(same => same));

    // "3 Locations"
    private static PlaceItem? Counted(List<string> words, int at) =>
        at + 1 < words.Count && words[at].All(char.IsAsciiDigit) && words[at + 1] is "location" or "locations" ? new(PlaceKind.NoPlace, [words[at], words[at + 1]], null) : null;

    private static List<string> Validate(PlacesDocument document)
    {
        var errors = new List<string>();
        if (document.SchemaVersion != 1)
        {
            errors.Add("schemaVersion must be 1.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        void CheckName(string list, string? name) => errors.Add(Key(name ?? "").Length == 0 ? $"{list}: a name is blank." : !names.Add(Key(name ?? "")) ? $"{list}: '{name}' is listed twice." : "");
        foreach (var country in document.Countries ?? [])
        {
            CheckName("countries", country);
        }

        foreach (var city in document.Cities ?? [])
        {
            CheckName("cities", city);
        }

        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var region in document.Regions ?? [])
        {
            errors.Add((document.Countries ?? []).Contains(region?.Country) ? "" : $"regions: '{region?.Country}' isn't a listed country.");
            foreach (var (code, name) in region?.Codes ?? new Dictionary<string, string>())
            {
                errors.Add(code.Length != 2 || !code.All(char.IsAsciiLetterUpper) ? $"regions: '{code}' must be two capital letters." : !codes.Add(code) ? $"regions: '{code}' is listed twice." : "");
                CheckName("regions", name);
            }
        }

        foreach (var (text, name) in document.ShortNames ?? new Dictionary<string, string>())
        {
            errors.Add(text.Length == 0 || !text.All(char.IsAsciiLetterLower) ? $"shortNames: '{text}' must be one word in small letters." : "");
            errors.Add(names.Contains(Key(name)) ? "" : $"shortNames: '{text}' stands for '{name}', which isn't listed.");
        }

        foreach (var phrase in document.NotPlaces ?? [])
        {
            CheckName("notPlaces", phrase);
        }

        foreach (var phrase in document.AreaWords ?? [])
        {
            CheckName("areaWords", phrase);
        }

        errors.Add(document is { Regions.Count: > 0, ShortNames.Count: > 0, Cities.Count: > 0, Countries.Count: > 0, NotPlaces.Count: > 0, AreaWords.Count: > 0 } ? "" : "Every list needs at least one entry.");
        errors.RemoveAll(e => e.Length == 0);
        return errors;
    }

    private static string Key(string text) => string.Join(' ', RawWords(text).Select(word => Normalizer.FoldKey(Normalizer.Normalize(word).Text)));

    private static List<string> Words(string text) => RawWords(text).ConvertAll(Key);

    // Runs of letters, digits and marks as written, without the stops and apostrophes inside: "U.S." is "US".
    private static List<string> RawWords(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var c in text.Append(' '))
        {
            if (char.IsLetterOrDigit(c) || char.IsSurrogate(c) || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
            {
                word.Append(c);
            }
            else if (c is not ('.' or '\'' or '\u2019') && word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }

        return words;
    }

    private static byte[] Read()
    {
        using var stream = typeof(PlaceNames).Assembly.GetManifestResourceStream("JobRadar.Rating.Defaults.places.json")
            ?? throw new InvalidOperationException("The embedded place names couldn't be read.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }
}

internal enum PlaceKind
{
    Word,
    City,
    Region,
    Country,
    NoPlace,
}

/// <summary>
/// A known name or a single other word, folded. A region has the country it's in, and a country itself. Or is the city a
/// code can also stand for: "LA" is Louisiana or Los Angeles.
/// </summary>
internal sealed record PlaceItem(PlaceKind Kind, IReadOnlyList<string> Words, string? Country, PlaceItem? Or = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(PlacesDocument))]
internal sealed partial class PlacesJsonContext : JsonSerializerContext;
