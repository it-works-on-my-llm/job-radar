using System.Text.Json;
using System.Text.Json.Serialization;
using JobRadar.Extraction.Titles;

namespace JobRadar.Rating;

// Rule-set document v1. Every member is nullable so the validator reports what's missing; unknown members, rule
// types and value functions fail at load.
public sealed record RuleSetDocument(
    int? SchemaVersion,
    string? Name,
    double? Threshold,
    IReadOnlyList<Concept>? Concepts,
    IReadOnlyList<Knockout>? Knockouts,
    IReadOnlyList<Factor>? Factors);

/// <summary>A named group of terms that rules match in a posting's text.</summary>
public sealed record Concept(string? Id, IReadOnlyList<string>? Terms);

public enum TextField
{
    Title,
    Description,
}

/// <summary>A rule that excludes a posting outright, whatever its score.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(CompanyListKnockout), "companyList")]
[JsonDerivedType(typeof(TextConceptKnockout), "textConcept")]
[JsonDerivedType(typeof(TitleMatchKnockout), "titleMatch")]
[JsonDerivedType(typeof(AvoidTitlesKnockout), "avoidTitles")]
[JsonDerivedType(typeof(LevelRangeKnockout), "levelRange")]
[JsonDerivedType(typeof(WorkModesKnockout), "workModes")]
[JsonDerivedType(typeof(PlacesKnockout), "places")]
public abstract record Knockout(string? Id, string? Reason);

/// <summary>Excludes postings from the listed companies.</summary>
public sealed record CompanyListKnockout(string? Id, IReadOnlyList<string>? Companies, string? Reason) : Knockout(Id, Reason);

/// <summary>Excludes postings whose listed fields mention the concept.</summary>
public sealed record TextConceptKnockout(string? Id, string? Concept, IReadOnlyList<TextField>? Fields, string? Reason) : Knockout(Id, Reason);

// The knock-outs below compare the posting with the profile. Each is off when its profile field isn't set, and none
// excludes a posting for a detail it doesn't give.

/// <summary>Excludes postings whose title doesn't fit a wanted title at least this well.</summary>
public sealed record TitleMatchKnockout(string? Id, TitleFit? AtLeast, string? Reason) : Knockout(Id, Reason);

/// <summary>Excludes postings whose title has one of the phrases to avoid, whatever the plurals, hyphens or abbreviations.</summary>
public sealed record AvoidTitlesKnockout(string? Id, string? Reason) : Knockout(Id, Reason);

/// <summary>Excludes postings whose level is more than this many steps above or below the wanted range.</summary>
public sealed record LevelRangeKnockout(string? Id, int? StepsAbove, int? StepsBelow, string? Reason) : Knockout(Id, Reason);

/// <summary>Excludes postings whose work mode isn't one of the wanted ones.</summary>
public sealed record WorkModesKnockout(string? Id, string? Reason) : Knockout(Id, Reason);

/// <summary>Excludes on-site and hybrid postings whose locations are all outside the wanted places.</summary>
public sealed record PlacesKnockout(string? Id, string? Reason) : Knockout(Id, Reason);

public enum MissingMode
{
    Neutral,
    Penalize,
}

/// <summary>What a factor scores when the posting lacks its input: a neutral value (0.5 by default), or zero.</summary>
public sealed record MissingPolicy(MissingMode? Policy, double? Value);

/// <summary>Adds up to <see cref="MaxPoints"/> to the score: its value function's result (0 to 1) times the points.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(TextConceptsFactor), "textConcepts")]
[JsonDerivedType(typeof(WorkModeFactor), "workMode")]
[JsonDerivedType(typeof(SalaryFactor), "salary")]
[JsonDerivedType(typeof(AgeFactor), "age")]
[JsonDerivedType(typeof(CompanyListFactor), "companyList")]
[JsonDerivedType(typeof(TitleMatchFactor), "titleMatch")]
[JsonDerivedType(typeof(LevelFitFactor), "levelFit")]
[JsonDerivedType(typeof(WantedWorkModeFactor), "wantedWorkMode")]
[JsonDerivedType(typeof(PayAgainstMinimumFactor), "payAgainstMinimum")]
public abstract record Factor(string? Id, double? MaxPoints, ValueFunction? Value, MissingPolicy? Missing);

/// <summary>Field weights for concept matches; a missing weight counts as 0.</summary>
public sealed record FieldWeights(double? Title, double? Description);

/// <summary>How strongly the posting matches the concepts, weighted by field.</summary>
public sealed record TextConceptsFactor(string? Id, double? MaxPoints, IReadOnlyList<string>? Concepts, FieldWeights? FieldWeights, ValueFunction? Value, MissingPolicy? Missing)
    : Factor(Id, MaxPoints, Value, Missing);

/// <summary>The posting's work mode, looked up in a table keyed remote, hybrid, onsite and unknown.</summary>
public sealed record WorkModeFactor(string? Id, double? MaxPoints, ValueFunction? Value, MissingPolicy? Missing)
    : Factor(Id, MaxPoints, Value, Missing);

public enum SalaryBound
{
    Min,
    Max,
    Mid,
}

/// <summary>The posting's annual salary in one currency: its minimum, maximum or midpoint.</summary>
public sealed record SalaryFactor(string? Id, double? MaxPoints, string? Currency, SalaryBound? Bound, ValueFunction? Value, MissingPolicy? Missing)
    : Factor(Id, MaxPoints, Value, Missing);

/// <summary>Hours since the posting's effective date.</summary>
public sealed record AgeFactor(string? Id, double? MaxPoints, ValueFunction? Value, MissingPolicy? Missing)
    : Factor(Id, MaxPoints, Value, Missing);

/// <summary>Whether the posting's company is on the list.</summary>
public sealed record CompanyListFactor(string? Id, double? MaxPoints, IReadOnlyList<string>? Companies, ValueFunction? Value, MissingPolicy? Missing)
    : Factor(Id, MaxPoints, Value, Missing);

// The factors below compare the posting with the profile. When its profile field isn't set,
// anything is fine and each scores in full; its missing value is for postings that don't give the detail.

/// <summary>How well the title fits a wanted one, looked up in a table keyed strong, partial and none.</summary>
public sealed record TitleMatchFactor(string? Id, double? MaxPoints, ValueFunction? Value, MissingPolicy? Missing)
    : Factor(Id, MaxPoints, Value, Missing);

/// <summary>Steps the posting's level is outside the wanted range: 0 inside, positive above, negative below.</summary>
public sealed record LevelFitFactor(string? Id, double? MaxPoints, ValueFunction? Value, MissingPolicy? Missing)
    : Factor(Id, MaxPoints, Value, Missing);

/// <summary>Whether the work mode is wanted, looked up in a table keyed wanted, other and unknown.</summary>
public sealed record WantedWorkModeFactor(string? Id, double? MaxPoints, ValueFunction? Value, MissingPolicy? Missing)
    : Factor(Id, MaxPoints, Value, Missing);

/// <summary>The posting's yearly pay divided by the least wanted: 1 is exactly the minimum.</summary>
public sealed record PayAgainstMinimumFactor(string? Id, double? MaxPoints, SalaryBound? Bound, ValueFunction? Value, MissingPolicy? Missing)
    : Factor(Id, MaxPoints, Value, Missing);

/// <summary>Turns a factor's input into a value from 0 to 1.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "fn")]
[JsonDerivedType(typeof(PiecewiseLinearFunction), "piecewiseLinear")]
[JsonDerivedType(typeof(DecayFunction), "decay")]
[JsonDerivedType(typeof(TableFunction), "table")]
[JsonDerivedType(typeof(SaturationFunction), "saturation")]
[JsonDerivedType(typeof(BooleanFunction), "boolean")]
public abstract record ValueFunction;

/// <summary>Straight lines between [x, y] points, flat beyond the ends.</summary>
public sealed record PiecewiseLinearFunction(IReadOnlyList<IReadOnlyList<double>>? Points) : ValueFunction;

public enum DecayShape
{
    Exp,
    Gauss,
    Linear,
}

/// <summary>1 within <see cref="Offset"/> of <see cref="Origin"/>, falling to <see cref="Decay"/> at offset + scale.</summary>
public sealed record DecayFunction(DecayShape? Shape, double? Origin, double? Offset, double? Scale, double? Decay) : ValueFunction;

/// <summary>A value per key, and <see cref="Default"/> for keys the table doesn't list.</summary>
public sealed record TableFunction(IReadOnlyDictionary<string, double>? Values, double? Default) : ValueFunction;

/// <summary>x / (x + k): 0.5 at x = k, approaching 1 as x grows.</summary>
public sealed record SaturationFunction(double? K) : ValueFunction;

/// <summary>1 when true, 0 when false.</summary>
public sealed record BooleanFunction : ValueFunction;

internal sealed class TextFieldNames() : JsonStringEnumConverter<TextField>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);

internal sealed class TitleFitNames() : JsonStringEnumConverter<TitleFit>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);

internal sealed class MissingModeNames() : JsonStringEnumConverter<MissingMode>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);

internal sealed class SalaryBoundNames() : JsonStringEnumConverter<SalaryBound>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);

internal sealed class DecayShapeNames() : JsonStringEnumConverter<DecayShape>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    ReadCommentHandling = JsonCommentHandling.Disallow,
    AllowOutOfOrderMetadataProperties = true,
    Converters = [typeof(TextFieldNames), typeof(TitleFitNames), typeof(MissingModeNames), typeof(SalaryBoundNames), typeof(DecayShapeNames)])]
[JsonSerializable(typeof(RuleSetDocument))]
internal sealed partial class RuleSetJsonContext : JsonSerializerContext;
