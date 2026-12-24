using System.Text.Json.Serialization;
using JobRadar.Extraction.Structured;
using JobRadar.Extraction.Titles;

namespace JobRadar.Rating;

/// <summary>
/// What the scorer reads from a posting. Workplace is a workMode table key (remote, hybrid, onsite, unknown) or null
/// when it wasn't extracted; salary bounds are in minor units, and the period is year, month, week, day or hour.
/// </summary>
public sealed record ScoringInput(
    string Title,
    string Description,
    string? Company,
    string? Workplace,
    long? SalaryMin,
    long? SalaryMax,
    string? SalaryCurrency,
    string? SalaryPeriod,
    DateTimeOffset? EffectiveAt)
{
    /// <summary>The posting's locations as it gives them; empty when it gives none.</summary>
    public IReadOnlyList<string> Locations { get; init; } = [];
}

/// <summary>
/// What a factor or knock-out read from the posting: concept matches, the work mode, the yearly salary and its
/// currency, the hours since posting or the company. Compared with a profile: how the title fits a wanted one, the
/// phrase to avoid it has, the level, the yearly pay divided by the least wanted, and the locations outside the wanted
/// places. Fields it didn't read are empty, and those of the profile are then left out of a stored explanation.
/// </summary>
public sealed record Evidence(
    IReadOnlyList<ConceptMatch> Matches, string? Workplace, double? AnnualSalary, string? Currency, double? Hours, string? Company,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TitleMatch? Title = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Avoided = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LevelEvidence? Level = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? PayRatio = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Locations = null)
{
    public static Evidence None { get; } = new([], null, null, null, null, null);
}

/// <summary>
/// A factor's share of the score: value from 0 to 1, points = max × value, lost = max − points. Missing says the posting
/// lacks the detail, so the value is the factor's missing one. NotSet says that the profile doesn't ask for anything here,
/// so anything is fine and the value is 1.
/// </summary>
public sealed record FactorResult(
    string Id, string Type, double Value, double Points, double Max, double Lost, bool Missing, Evidence Evidence,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool NotSet = false);

/// <summary>A knock-out that fired, with the matches or company that fired it.</summary>
public sealed record KnockoutResult(string Id, Evidence Evidence);

/// <summary>
/// The score from 0 to 100 (0 when a knock-out fired), whether it reaches the threshold (Curated), how far below the
/// threshold it is, the knock-outs that fired, every factor's result and the reason codes: the ids of up to four
/// factors that lost points, most lost first, ties in rule-set order.
/// </summary>
public sealed record ScoreResult(
    double Score, bool Excluded, bool Curated, double Gap, IReadOnlyList<KnockoutResult> Knockouts, IReadOnlyList<FactorResult> Factors, IReadOnlyList<string> Reasons);

/// <summary>Scores postings against a compiled rule set and profile: pure, so the same plan, profile, input and time give the same result.</summary>
public static class Scorer
{
    private const double NeutralSalary = 0.4;
    private const double Neutral = 0.5;
    private const int MaxReasons = 4;

    public static ScoreResult Score(ScoringPlan plan, CompiledProfile profile, ScoringInput input, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(input);
        var compared = profile.Compare(input);
        var matches = plan.Matcher.Match(input.Title, TextField.Title).Concat(plan.Matcher.Match(input.Description, TextField.Description)).ToList();
        var company = input.Company is { } name ? ScoringPlan.CompanyKey(name) : null;

        var knockouts = new List<KnockoutResult>();
        foreach (var knockout in plan.Knockouts)
        {
            var evidence = knockout.Rule switch
            {
                CompanyListKnockout when company is not null && knockout.Companies.Contains(company) => Evidence.None with { Company = input.Company },
                TextConceptKnockout text when matches.Where(m => m.ConceptId == text.Concept && (text.Fields ?? []).Contains(m.Field)).ToList() is [_, ..] found =>
                    Evidence.None with { Matches = found },
                TitleMatchKnockout least when compared.Title is { } title && title.Fit < least.AtLeast => Evidence.None with { Title = title },
                AvoidTitlesKnockout when compared.Avoided is { } phrase => Evidence.None with { Avoided = phrase },
                LevelRangeKnockout range when compared.Level is { } level && (level.StepsOutside > range.StepsAbove || -level.StepsOutside > range.StepsBelow) =>
                    Evidence.None with { Level = level },
                WorkModesKnockout when compared.WorkMode == "other" => Evidence.None with { Workplace = input.Workplace },
                PlacesKnockout when compared.ElsewhereIn is { } locations => Evidence.None with { Locations = locations },
                _ => null,
            };
            if (evidence is not null)
            {
                knockouts.Add(new(knockout.Rule.Id ?? "", evidence));
            }
        }

        var factors = new List<FactorResult>();
        foreach (var factor in plan.Factors)
        {
            var (value, evidence) = Evaluate(factor, profile, compared, input, matches, company, asOf);
            var notSet = !IsSet(factor.Rule, profile);
            var missing = value is null && !notSet;
            var max = factor.Rule.MaxPoints ?? 0;
            value ??= notSet ? 1
                : factor.Rule.Missing?.Policy == MissingMode.Penalize ? 0
                : factor.Rule.Missing?.Value ?? (factor.Rule is SalaryFactor or PayAgainstMinimumFactor ? NeutralSalary : Neutral);
            var points = max * value.Value;
            factors.Add(new(factor.Rule.Id ?? "", RuleSet.FactorType(factor.Rule), value.Value, points, max, max - points, missing, evidence, notSet));
        }

        var excluded = knockouts.Count > 0;
        var score = excluded ? 0 : Math.Round(Math.Clamp(factors.Sum(f => f.Points), 0, 100), 2, MidpointRounding.AwayFromZero);
        var reasons = factors.Where(f => f.Lost > 0).OrderByDescending(f => f.Lost).Take(MaxReasons).Select(f => f.Id).ToList();
        return new(score, excluded, !excluded && score >= plan.Threshold, Math.Round(Math.Max(0, plan.Threshold - score), 2, MidpointRounding.AwayFromZero), knockouts, factors, reasons);
    }

    private static bool IsSet(Factor factor, CompiledProfile profile) => factor switch
    {
        TitleMatchFactor => profile.HasTitles,
        LevelFitFactor => profile.HasLevels,
        WantedWorkModeFactor => profile.HasWorkModes,
        PayAgainstMinimumFactor => profile.Pay is not null,
        _ => true,
    };

    // The factor's value, or null when the posting lacks its input, and what it read. Compiled plans pair each factor with
    // its evaluator.
    private static (double? Value, Evidence Evidence) Evaluate(
        CompiledFactor factor, CompiledProfile profile, ProfileComparison compared, ScoringInput input, List<ConceptMatch> matches, string? company, DateTimeOffset asOf)
    {
        switch (factor.Rule, factor.Value)
        {
            case (TextConceptsFactor text, NumberEvaluator fn):
                var found = matches.Where(m => (text.Concepts ?? []).Contains(m.ConceptId)).ToList();
                var x = found.Sum(m => (m.Field == TextField.Title ? text.FieldWeights?.Title : text.FieldWeights?.Description) ?? 0);
                return (fn.Evaluate(x), Evidence.None with { Matches = found });
            case (WorkModeFactor, TableEvaluator fn):
                return (input.Workplace is { } key ? fn.Evaluate(key) : null, Evidence.None with { Workplace = input.Workplace });
            case (SalaryFactor salary, NumberEvaluator fn):
                var annual = AnnualSalary(salary.Currency, salary.Bound, input);
                return (annual is { } amount ? fn.Evaluate(amount) : null, Evidence.None with { AnnualSalary = annual, Currency = annual is null ? null : salary.Currency });
            case (AgeFactor, NumberEvaluator fn):
                double? hours = input.EffectiveAt is { } effective ? Math.Max(0, (asOf - effective).TotalHours) : null;
                return (hours is { } h ? fn.Evaluate(h) : null, Evidence.None with { Hours = hours });
            case (CompanyListFactor, BooleanEvaluator):
                return (company is null ? null : BooleanEvaluator.Evaluate(factor.Companies.Contains(company)), Evidence.None with { Company = input.Company });
            case (TitleMatchFactor, TableEvaluator fn):
                return (compared.Title is { } title ? fn.Evaluate(title.Fit switch { TitleFit.Strong => "strong", TitleFit.Partial => "partial", _ => "none" }) : null,
                    Evidence.None with { Title = compared.Title });
            case (LevelFitFactor, NumberEvaluator fn):
                return (compared.Level is { } level ? fn.Evaluate(level.StepsOutside) : null, Evidence.None with { Level = compared.Level });
            case (WantedWorkModeFactor, TableEvaluator fn):
                return compared.WorkMode is { } mode ? (fn.Evaluate(mode), Evidence.None with { Workplace = input.Workplace ?? "unknown" }) : (null, Evidence.None);
            case (PayAgainstMinimumFactor pay, NumberEvaluator fn):
                return profile.Pay is var (least, currency) && AnnualSalary(currency, pay.Bound, input) is { } yearly
                    ? (fn.Evaluate(yearly / least), Evidence.None with { AnnualSalary = yearly, Currency = currency, PayRatio = yearly / least })
                    : (null, Evidence.None);
            default:
                throw new InvalidOperationException($"Factor {factor.Rule.Id} has no evaluator for its type.");
        }
    }

    /// <summary>How many of a pay period make a year of full-time work, or null when the period isn't known.</summary>
    internal static double? PerYear(string? period) => period switch
    {
        "year" => 1,
        "month" => 12,
        "week" => 52,
        "day" => 260,
        "hour" => 2080,
        _ => null,
    };

    /// <summary>The salary as a yearly amount in the wanted currency, or null when it's in another currency or period is unknown.</summary>
    private static double? AnnualSalary(string? wanted, SalaryBound? bound, ScoringInput input)
    {
        var perYear = PerYear(input.SalaryPeriod);
        if (perYear is null || input.SalaryCurrency is not { } currency || !string.Equals(currency, wanted, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var unit = Math.Pow(10, StructuredMapping.Default.MinorUnits(currency));
        double? min = input.SalaryMin / unit * perYear;
        double? max = input.SalaryMax / unit * perYear;
        return bound switch
        {
            SalaryBound.Min => min ?? max,
            SalaryBound.Max => max ?? min,
            _ => (min + max) / 2 ?? min ?? max,
        };
    }
}
