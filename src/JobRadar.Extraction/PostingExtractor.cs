using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobRadar.Data;
using JobRadar.Extraction.Dates;
using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Structured;
using JobRadar.Extraction.Titles;
using JobRadar.Sources;

namespace JobRadar.Extraction;

/// <summary>Runs every extractor on a posting and turns the results into the plain fields the store keeps.</summary>
public static class PostingExtractor
{
    /// <summary>The evidence blob's internal format.</summary>
    public const int EvidenceFormat = 1;

    // Fixed Brotli settings, so equal evidence always compresses to equal bytes.
    private const int BrotliQuality = 5;
    private const int BrotliWindow = 22;

    public static PostingFields Extract(SourceRow source, MappedPosting posting, DateTimeOffset firstSighting, DateTimeOffset fetchedAt) =>
        Extract(source, posting, firstSighting, fetchedAt, LanguagePack.English, StructuredMapping.Default);

    /// <summary>
    /// The posting's stored fields. Codes are the numeric values of the pinned enums, salary amounts are whole minor
    /// units, dates are UTC Unix seconds and locations a JSON array. <paramref name="firstSighting"/> is the seen
    /// key's first sighting, so the effective date never moves later on a repost. Never throws on posting content.
    /// </summary>
    public static PostingFields Extract(
        SourceRow source, MappedPosting posting, DateTimeOffset firstSighting, DateTimeOffset fetchedAt, LanguagePack pack, StructuredMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(posting);
        var title = TitleCleaner.Clean(posting.Title, pack);
        var keys = TitleKeys.Derive(title, pack);
        var seniority = Seniority.Detect(title, pack);
        var fields = StructuredExtractor.Extract(posting, source, pack, mapping);
        var posted = PostingDates.Posted(posting, source, fetchedAt, mapping);
        var effective = PostingDates.Effective(firstSighting, posted);
        var salary = fields.Salary?.Value;
        var titlePath = posting.Fields.TryGetValue(FieldTarget.Title, out var titleField) ? titleField.Path : "title";

        List<EvidenceValue> values = [];
        Add(values, "seniority", seniority is null ? null : new Extracted<string>(seniority.Level, Origin.Derived, titlePath, "titles.seniority", seniority.Confidence, Caveats.None));
        Add(values, "salary", fields.Salary);
        Add(values, "workplace", fields.Workplace);
        Add(values, "employmentType", fields.EmploymentType);
        Add(values, "locations", fields.Locations);
        Add(values, "company", fields.Company);
        Add(values, "department", fields.Department);
        Add(values, "posted", posted);
        Add(values, "effective", effective);
        var evidence = new EvidenceDocument(EvidenceFormat, values, seniority?.Words);

        return new PostingFields(
            title, keys.TitleKey, keys.FamilyKey, seniority?.Level, seniority is null ? null : (int)seniority.Confidence,
            fields.Company?.Value, fields.Department?.Value, fields.Locations is { } places ? JsonArray(places.Value) : null,
            fields.Workplace is { } workplace ? (int)workplace.Value : null,
            fields.EmploymentType is { } employment ? (int)employment.Value : null,
            salary?.Min is { } min ? mapping.ToMinorUnits(min, salary.Currency) : null,
            salary?.Max is { } max ? mapping.ToMinorUnits(max, salary.Currency) : null,
            salary?.Currency, salary is null ? null : (int)salary.Period,
            posted?.Value.ToUnixTimeSeconds(), effective.Value.ToUnixTimeSeconds(),
            Compress(JsonSerializer.SerializeToUtf8Bytes(evidence, EvidenceJsonContext.Default.EvidenceDocument)),
            fields.ConfigVersion, StructuredFields.ExtractorVersion);
    }

    private static void Add<T>(List<EvidenceValue> values, string field, Extracted<T>? value)
    {
        if (value is not null)
        {
            values.Add(new(field, value.Origin, value.SourcePath, value.RuleId, value.Confidence, value.Flags));
        }
    }

    private static string JsonArray(IReadOnlyList<string> items)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();
            foreach (var item in items)
            {
                json.WriteStringValue(item);
            }

            json.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static byte[] Compress(byte[] data)
    {
        var compressed = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
        return BrotliEncoder.TryCompress(data, compressed, out var written, BrotliQuality, BrotliWindow)
            ? compressed[..written]
            : throw new InvalidOperationException("Brotli couldn't compress the evidence.");
    }
}

/// <summary>
/// Evidence format 1, stored Brotli-compressed in posting.evidence: the format number, one entry per extracted value
/// (seniority, salary, workplace, employmentType, locations, company, department, posted, effective; absent values are
/// left out) and the words the seniority matched. Internal: read only by this project's own tools.
/// </summary>
internal sealed record EvidenceDocument(int Format, IReadOnlyList<EvidenceValue> Values, string? SeniorityWords);

/// <summary>One value's provenance: the field, its origin, the source path, the rule, the confidence and its flags.</summary>
internal sealed record EvidenceValue(string Field, Origin Origin, string SourcePath, string RuleId, Confidence Confidence, Caveats Flags);

internal sealed class OriginNames() : JsonStringEnumConverter<Origin>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);

internal sealed class CaveatNames() : JsonStringEnumConverter<Caveats>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    Converters = [typeof(OriginNames), typeof(ConfidenceNames), typeof(CaveatNames)])]
[JsonSerializable(typeof(EvidenceDocument))]
internal sealed partial class EvidenceJsonContext : JsonSerializerContext;
