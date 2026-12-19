using System.Security.Cryptography;
using System.Text;
using JobRadar.Extraction.Packs;

namespace JobRadar.Extraction.Structured;

/// <summary>Where an extracted value came from.</summary>
public enum Origin
{
    StructuredAts,
    JsonLd,
    BoardMeta,
    Text,
    Derived,
    UserCorrection,
}

/// <summary>What a reader of an extracted value should know about it.</summary>
[Flags]
public enum Caveats
{
    None = 0,
    Inferred = 1,
    Conflict = 2,
    Ambiguous = 4,
    PartialRange = 8,
    Implausible = 16,
}

/// <summary>A value with its provenance: origin, the source path it was read from, the rule that made it, confidence and flags.</summary>
public sealed record Extracted<T>(T Value, Origin Origin, string SourcePath, string RuleId, Confidence Confidence, Caveats Flags);

/// <summary>Stored as posting.workplace (migration 0004): the numbers must not change.</summary>
public enum WorkplaceType
{
    Unknown = 0,
    Remote = 1,
    Hybrid = 2,
    Onsite = 3,
}

/// <summary>Stored as posting.employment_type (migration 0004): the numbers must not change.</summary>
public enum EmploymentType
{
    Unknown = 0,
    FullTime = 1,
    PartTime = 2,
    Contract = 3,
    Temporary = 4,
    Internship = 5,
}

/// <summary>Stored as posting.salary_period (migration 0004): the numbers must not change.</summary>
public enum SalaryPeriod
{
    Unknown = 0,
    Year = 1,
    Month = 2,
    Week = 3,
    Day = 4,
    Hour = 5,
}

/// <summary>A salary range as posted: either bound may be missing, and the currency is an ISO-style three-letter code or none.</summary>
public sealed record Salary(decimal? Min, decimal? Max, string? Currency, SalaryPeriod Period);

/// <summary>A posting's structured fields, with the config and extractor versions that produced them.</summary>
public sealed record StructuredFields(
    Extracted<Salary>? Salary,
    Extracted<WorkplaceType>? Workplace,
    Extracted<EmploymentType>? EmploymentType,
    Extracted<IReadOnlyList<string>>? Locations,
    Extracted<string>? Company,
    Extracted<string>? Department,
    string ConfigVersion)
{
    /// <summary>Raised whenever the extractor's rules change, so stored results can be found and redone.</summary>
    public const int ExtractorVersion = 1;

    /// <summary>The lowercase hex SHA-256 of the pack's and the mapping's ConfigVersion joined with '|'.</summary>
    public static string ConfigVersionOf(LanguagePack pack, StructuredMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentNullException.ThrowIfNull(mapping);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{pack.ConfigVersion}|{mapping.ConfigVersion}")));
    }
}
