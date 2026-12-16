using System.Text.Json;
using System.Text.Json.Serialization;

namespace JobRadar.Sources;

// Definition format v1. Every member is nullable so the validator, not the deserializer, reports
// missing members with their location. Unknown members and enum values fail at load.
public sealed record SourceDefinition(
    int? FormatVersion,
    string? Id,
    string? Name,
    string? DefinitionVersion,
    string? MinEngineVersion,
    string? Credit,
    IReadOnlyList<string>? Hosts,
    Politeness? Politeness,
    Limits? Limits,
    Board? Board,
    Discovery? Discovery,
    ListSpec? List,
    DetailSpec? Detail,
    IReadOnlyDictionary<string, FieldMapping>? Fields,
    Health? Health);

public sealed record Politeness(double? InitialRps, double? MaxRps);

public sealed record Limits(int? MaxPages, int? MaxRecords, long? MaxBytes, int? TimeoutSeconds);

public sealed record Board(KeyFormat? KeyFormat);

public sealed record Discovery(IReadOnlyList<string>? UrlPatterns);

public sealed record RequestSpec(
    RequestMethod? Method,
    string? UrlTemplate,
    IReadOnlyDictionary<string, string>? Query,
    IReadOnlyDictionary<string, string>? Headers,
    JsonElement? Body);

public sealed record ListSpec(RequestSpec? Request, ResponseFormat? Format, string? Records, Pagination? Pagination);

/// <summary>
/// Param names the query parameter that carries the offset, page or cursor; PageSize is the
/// offset step; NextPath points at the next cursor, URL or link in the response.
/// </summary>
public sealed record Pagination(PaginationStyle? Style, string? Param, int? PageSize, string? NextPath, IReadOnlyList<StopCondition>? StopWhen);

public sealed record DetailSpec(RequestSpec? Request, DetailWhen? When);

/// <summary>Path, or Paths read in order with their nodes concatenated; exactly one is set.</summary>
public sealed record FieldMapping(string? Path, IReadOnlyList<string>? Paths, IReadOnlyList<Transform>? Transforms);

/// <summary>One named transform. Arg is the join separator, prefix, or match pattern; Map is the map table.</summary>
public sealed record Transform(TransformName? Op, string? Arg, IReadOnlyDictionary<string, string>? Map);

public sealed record Health(IReadOnlyList<string>? RequiredFields, bool? ExpectNonEmpty);

[JsonConverter(typeof(EnumNames<KeyFormat>))]
public enum KeyFormat { Slug, Numeric }

[JsonConverter(typeof(EnumNames<RequestMethod>))]
public enum RequestMethod { Get, Post }

[JsonConverter(typeof(EnumNames<ResponseFormat>))]
public enum ResponseFormat { Json, Xml, Html }

[JsonConverter(typeof(EnumNames<PaginationStyle>))]
public enum PaginationStyle { None, Offset, Page, Cursor, NextUrl, LinkHeader, NextLink }

[JsonConverter(typeof(EnumNames<StopCondition>))]
public enum StopCondition { EmptyPage, NoNext, TotalReached, MaxPages }

[JsonConverter(typeof(EnumNames<DetailWhen>))]
public enum DetailWhen { NewOrChanged }

[JsonConverter(typeof(EnumNames<TransformName>))]
public enum TransformName
{
    [JsonStringEnumMemberName("toString")]
    ToText,
    Trim,
    Lower,
    First,
    Join,
    Map,
    Prefix,
    AbsoluteUrl,
    ParseIsoDate,
    ParseUnixSeconds,
    ParseUnixMillis,
    Match,
    HtmlDecode,
}

/// <summary>The closed set of fields a definition can fill.</summary>
public enum FieldTarget
{
    SourceJobId, Title, ListingUrl, ApplyUrl, RequisitionId, Company, Department, Location, WorkplaceType,
    EmploymentType, PostedAt, UpdatedAt, DescriptionHtml, SalaryMin, SalaryMax, SalaryCurrency, SalaryPeriod, SalaryText,
}

/// <summary>Enum values as camelCase names (GET and POST also parse), never as numbers.</summary>
internal sealed class EnumNames<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
    where T : struct, Enum;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    ReadCommentHandling = JsonCommentHandling.Disallow)]
[JsonSerializable(typeof(SourceDefinition))]
internal sealed partial class DefinitionJsonContext : JsonSerializerContext;
