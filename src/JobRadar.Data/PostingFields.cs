using System.Security.Cryptography;
using System.Text.Json;

namespace JobRadar.Data;

/// <summary>
/// A posting's extracted fields as stored, in plain types; migration 0004 documents each column and its codes.
/// Seniority is a level name and SeniorityConfidence 0 high, 1 medium, 2 low. Locations is a JSON array of
/// strings. Workplace, EmploymentType and SalaryPeriod are the 0004 codes. Salary amounts are whole minor units.
/// PostedAt and EffectiveAt are UTC Unix seconds. Evidence is the extractor's encoded provenance.
/// </summary>
public sealed record PostingFields(
    string? TitleClean, string? TitleKey, string? TitleFamilyKey, string? Seniority, int? SeniorityConfidence,
    string? Company, string? Department, string? Locations, int? Workplace, int? EmploymentType,
    long? SalaryMinMinor, long? SalaryMaxMinor, string? SalaryCurrency, int? SalaryPeriod,
    long? PostedAt, long? EffectiveAt, byte[]? Evidence, string? ConfigVersion, int? ExtractorVersion)
{
    /// <summary>
    /// The first 16 bytes of SHA-256 over the canonical encoding: one compact JSON object written by
    /// <see cref="Utf8JsonWriter"/> with default options, so non-ASCII, quotes and HTML characters in strings are
    /// escaped as \uXXXX. Every property appears in the order declared here under its camelCase name, nulls are
    /// written as null, numbers as JSON integers in invariant form and Evidence as base64. Equal fields always give
    /// equal bytes, so ingest can tell when they changed.
    /// </summary>
    public byte[] Hash()
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            Text(json, "titleClean", TitleClean);
            Text(json, "titleKey", TitleKey);
            Text(json, "titleFamilyKey", TitleFamilyKey);
            Text(json, "seniority", Seniority);
            Number(json, "seniorityConfidence", SeniorityConfidence);
            Text(json, "company", Company);
            Text(json, "department", Department);
            Text(json, "locations", Locations);
            Number(json, "workplace", Workplace);
            Number(json, "employmentType", EmploymentType);
            Number(json, "salaryMinMinor", SalaryMinMinor);
            Number(json, "salaryMaxMinor", SalaryMaxMinor);
            Text(json, "salaryCurrency", SalaryCurrency);
            Number(json, "salaryPeriod", SalaryPeriod);
            Number(json, "postedAt", PostedAt);
            Number(json, "effectiveAt", EffectiveAt);
            if (Evidence is null)
            {
                json.WriteNull("evidence");
            }
            else
            {
                json.WriteBase64String("evidence", Evidence);
            }

            Text(json, "configVersion", ConfigVersion);
            Number(json, "extractorVersion", ExtractorVersion);
            json.WriteEndObject();
        }

        return SHA256.HashData(buffer.ToArray())[..16];
    }

    private static void Text(Utf8JsonWriter json, string name, string? value)
    {
        if (value is null)
        {
            json.WriteNull(name);
        }
        else
        {
            json.WriteString(name, value);
        }
    }

    private static void Number(Utf8JsonWriter json, string name, long? value)
    {
        if (value is { } number)
        {
            json.WriteNumber(name, number);
        }
        else
        {
            json.WriteNull(name);
        }
    }
}

/// <summary>A posting's stored fields and their hash.</summary>
public sealed record StoredFields(PostingFields Fields, byte[]? FieldsHash);
