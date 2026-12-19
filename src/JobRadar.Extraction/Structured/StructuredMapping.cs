using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobRadar.Extraction.Packs;

namespace JobRadar.Extraction.Structured;

/// <summary>A board's text and the fixed value it means, as stored in the mapping file.</summary>
public sealed record MappingEntry(string? Text, string? Value);

/// <summary>How far a source definition's posted date can be trusted.</summary>
public sealed record PostedDateEntry(string? Definition, Confidence? Confidence);

/// <summary>A currency whose minor unit isn't the default, as an ISO 4217 code and its number of decimal digits.</summary>
public sealed record MinorUnitEntry(string? Code, int? Digits);

/// <summary>Minor-unit digits: the default and the currencies that differ from it.</summary>
public sealed record CurrencyMinorUnits(int? Default, IReadOnlyList<MinorUnitEntry>? Exceptions);

// Mapping schema v1. Every member is nullable so the validator reports what's missing; unknown members fail at load.
public sealed record MappingDocument(
    int? SchemaVersion,
    IReadOnlyList<MappingEntry>? Workplace,
    IReadOnlyList<MappingEntry>? EmploymentType,
    IReadOnlyList<MappingEntry>? SalaryPeriod,
    IReadOnlyList<PostedDateEntry>? PostedDate,
    CurrencyMinorUnits? CurrencyMinorUnits);

/// <summary>
/// Turns the values boards use for workplace, employment type and salary period into fixed values, and holds each
/// source's posted-date confidence and each currency's minor unit: data, not code.
/// </summary>
public sealed class StructuredMapping
{
    private static readonly Lazy<StructuredMapping> _default = new(() => Load(Embedded.Read("Mappings.structured.json")));
    private static readonly decimal[] _powersOfTen = [1m, 10m, 100m, 1000m, 10000m];

    private readonly Dictionary<string, WorkplaceType> _workplace;
    private readonly Dictionary<string, EmploymentType> _employmentType;
    private readonly Dictionary<string, SalaryPeriod> _salaryPeriod;
    private readonly Dictionary<string, Confidence> _postedDate;
    private readonly Dictionary<string, int> _minorUnits;
    private readonly int _defaultMinorUnits;

    private StructuredMapping(MappingDocument mapping, string configVersion)
    {
        _workplace = Compile<WorkplaceType>(mapping.Workplace!);
        _employmentType = Compile<EmploymentType>(mapping.EmploymentType!);
        _salaryPeriod = Compile<SalaryPeriod>(mapping.SalaryPeriod!);
        _postedDate = mapping.PostedDate!.ToDictionary(e => e.Definition!, e => e.Confidence!.Value, StringComparer.Ordinal);
        _minorUnits = (mapping.CurrencyMinorUnits!.Exceptions ?? []).ToDictionary(e => e.Code!, e => e.Digits!.Value, StringComparer.OrdinalIgnoreCase);
        _defaultMinorUnits = mapping.CurrencyMinorUnits.Default!.Value;
        ConfigVersion = configVersion;
    }

    /// <summary>The embedded mapping.</summary>
    public static StructuredMapping Default => _default.Value;

    /// <summary>The lowercase hex SHA-256 of the mapping's bytes.</summary>
    public string ConfigVersion { get; }

    /// <summary>The value a board's text means, or null when the mapping doesn't know it.</summary>
    public WorkplaceType? MapWorkplace(string text) => _workplace.TryGetValue(Key(text), out var v) ? v : null;

    public EmploymentType? MapEmploymentType(string text) => _employmentType.TryGetValue(Key(text), out var v) ? v : null;

    public SalaryPeriod? MapSalaryPeriod(string text) => _salaryPeriod.TryGetValue(Key(text), out var v) ? v : null;

    /// <summary>How far a definition's posted date can be trusted; a definition the mapping doesn't list gets Medium.</summary>
    public Confidence PostedDateConfidence(string definitionId) => _postedDate.GetValueOrDefault(definitionId, Confidence.Medium);

    /// <summary>The currency's minor-unit digits (JPY 0, USD 2, KWD 3), or the default for no currency or an unlisted one.</summary>
    public int MinorUnits(string? currency) => currency is not null && _minorUnits.TryGetValue(currency, out var digits) ? digits : _defaultMinorUnits;

    /// <summary>
    /// The amount in whole minor units (120000 USD is 12000000 cents), rounded half to even at the minor unit; null when
    /// it doesn't fit in a long.
    /// </summary>
    public long? ToMinorUnits(decimal amount, string? currency)
    {
        try
        {
            var scaled = Math.Round(amount * _powersOfTen[MinorUnits(currency)], MidpointRounding.ToEven);
            return scaled is >= long.MinValue and <= long.MaxValue ? (long)scaled : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>Texts match as their normalized, folded tokens joined by spaces: "Full-Time" and "full-time" agree.</summary>
    public static string Key(string text) => string.Join(' ', LanguagePack.Words(text));

    /// <summary>Reads and validates a mapping, throwing <see cref="InvalidDataException"/> with every problem found.</summary>
    public static StructuredMapping Load(byte[] json)
    {
        ArgumentNullException.ThrowIfNull(json);
        MappingDocument? mapping;
        try
        {
            mapping = JsonSerializer.Deserialize(json, MappingJsonContext.Default.MappingDocument);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The structured mapping isn't valid: {exception.Message}", exception);
        }

        var errors = mapping is null ? ["The mapping is empty."] : Validate(mapping);
        return errors.Count == 0
            ? new(mapping!, Convert.ToHexStringLower(SHA256.HashData(json)))
            : throw new InvalidDataException($"The structured mapping isn't valid: {string.Join(" ", errors)}");
    }

    /// <summary>Checks a mapping and reports every problem: known values only, no text twice within a section, no empty section.</summary>
    public static IReadOnlyList<string> Validate(MappingDocument mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        var errors = new List<string>();
        if (mapping.SchemaVersion != 1)
        {
            errors.Add("schemaVersion must be 1.");
        }

        Check<WorkplaceType>("workplace", mapping.Workplace, errors);
        Check<EmploymentType>("employmentType", mapping.EmploymentType, errors);
        Check<SalaryPeriod>("salaryPeriod", mapping.SalaryPeriod, errors);
        CheckPostedDate(mapping.PostedDate, errors);
        CheckMinorUnits(mapping.CurrencyMinorUnits, errors);
        return errors;
    }

    private static void CheckPostedDate(IReadOnlyList<PostedDateEntry>? entries, List<string> errors)
    {
        if (entries is not { Count: > 0 })
        {
            errors.Add("postedDate must list at least one entry.");
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Definition))
            {
                errors.Add("postedDate: an entry has no definition.");
            }
            else if (!seen.Add(entry.Definition))
            {
                errors.Add($"postedDate: '{entry.Definition}' is listed twice.");
            }

            if (entry.Confidence is null)
            {
                errors.Add($"postedDate: '{entry.Definition}' has no confidence.");
            }
        }
    }

    private static void CheckMinorUnits(CurrencyMinorUnits? units, List<string> errors)
    {
        if (units is null)
        {
            errors.Add("currencyMinorUnits is missing.");
            return;
        }

        if (units.Default is not (>= 0 and <= 4))
        {
            errors.Add($"currencyMinorUnits: the default is {units.Default?.ToString(CultureInfo.InvariantCulture) ?? "missing"}; digits must be 0 to 4.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in units.Exceptions ?? [])
        {
            var at = $"currencyMinorUnits: '{entry.Code}'";
            if (entry.Code is not { Length: 3 } code || !code.All(char.IsAsciiLetterUpper))
            {
                errors.Add($"{at} isn't three uppercase letters.");
            }
            else if (!seen.Add(code))
            {
                errors.Add($"{at} is listed twice.");
            }

            if (entry.Digits is not (>= 0 and <= 4))
            {
                errors.Add($"{at} has digits {entry.Digits?.ToString(CultureInfo.InvariantCulture) ?? "missing"}; digits must be 0 to 4.");
            }
        }
    }

    private static void Check<T>(string section, IReadOnlyList<MappingEntry>? entries, List<string> errors)
        where T : struct, Enum
    {
        if (entries is not { Count: > 0 })
        {
            errors.Add($"{section} must list at least one entry.");
            return;
        }

        var names = Names<T>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var key = Key(entry.Text ?? "");
            var at = $"{section}: '{entry.Text}'";
            if (key.Length == 0)
            {
                errors.Add($"{section}: an entry has no words.");
            }
            else if (!seen.Add(key))
            {
                errors.Add($"{at} is listed twice.");
            }

            if (entry.Value is null || !names.ContainsKey(entry.Value))
            {
                errors.Add($"{at} maps to '{entry.Value}', which isn't a known value ({string.Join(", ", names.Keys)}).");
            }
        }
    }

    private static Dictionary<string, T> Compile<T>(IReadOnlyList<MappingEntry> entries)
        where T : struct, Enum
    {
        var names = Names<T>();
        return entries.ToDictionary(e => Key(e.Text!), e => names[e.Value!], StringComparer.Ordinal);
    }

    /// <summary>A value's camelCase name, as the file spells it: fullTime, onsite.</summary>
    private static Dictionary<string, T> Names<T>()
        where T : struct, Enum =>
        Enum.GetValues<T>().ToDictionary(v => JsonNamingPolicy.CamelCase.ConvertName(v.ToString()), StringComparer.Ordinal);
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    ReadCommentHandling = JsonCommentHandling.Disallow,
    Converters = [typeof(ConfidenceNames)])]
[JsonSerializable(typeof(MappingDocument))]
internal sealed partial class MappingJsonContext : JsonSerializerContext;
