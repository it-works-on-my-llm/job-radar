using System.Globalization;
using JobRadar.Extraction.Titles;
using JobRadar.Rating;

namespace JobRadar.App.ViewModels;

/// <summary>What each factor and knock-out found, in words, for the detail pane. Amounts are written in the current culture.</summary>
public static class EvidenceWords
{
    public const string NoPreference = "you have no preference";
    public const string NotSaid = "the posting doesn't say";
    public const string NothingFound = "nothing found";

    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    /// <summary>
    /// A factor's words. <paramref name="payCurrency"/> is the posting's own: pay that couldn't be compared because it's in
    /// another currency isn't pay the posting left out.
    /// </summary>
    public static string For(FactorResult factor, string? payCurrency = null)
    {
        ArgumentNullException.ThrowIfNull(factor);
        return factor.NotSet ? NoPreference
            : !factor.Missing ? For(factor.Evidence)
            : factor.Type is "payAgainstMinimum" or "salary" && payCurrency is not null ? $"its pay in {payCurrency} can't be compared"
            : NotSaid;
    }

    /// <summary>
    /// A knock-out's line: its reason, then what it found. The reason is the one in the rules that scored the posting, or
    /// null when they have none, and then the id stands in for it.
    /// </summary>
    public static string For(KnockoutResult knockout, string? reason)
    {
        ArgumentNullException.ThrowIfNull(knockout);
        var why = string.IsNullOrWhiteSpace(reason) ? knockout.Id : reason.Trim();
        return For(knockout.Evidence) is var found && found != NothingFound ? $"Left out: {why} ({found})" : $"Left out: {why}";
    }

    /// <summary>What was read, whichever evidence there is.</summary>
    public static string For(Evidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        var parts = new List<string>();
        if (evidence.Matches.Count > 0)
        {
            parts.Add("matched " + string.Join(", ", evidence.Matches.Select(m => $"{m.Term} ({m.Field.ToString().ToLowerInvariant()})").Distinct(StringComparer.Ordinal)));
        }

        if (evidence.Title is { } title)
        {
            parts.Add(Title(title));
        }

        if (evidence.Avoided is { } phrase)
        {
            parts.Add($"the title has \"{phrase}\"");
        }

        if (evidence.Level is { } level)
        {
            parts.Add(Level(level));
        }

        if (evidence.Workplace is { } workplace)
        {
            parts.Add(workplace switch { "unknown" => NotSaid, "onsite" => "work mode on-site", _ => "work mode " + workplace });
        }

        if (evidence.Locations is { Count: > 0 } locations)
        {
            // A location often has commas of its own.
            parts.Add("in " + string.Join("; ", locations));
        }

        if (evidence.AnnualSalary is { } salary)
        {
            parts.Add(string.Create(Culture, $"salary {salary:N0} {evidence.Currency} a year").Replace("  ", " ", StringComparison.Ordinal) + Share(evidence.PayRatio));
        }

        if (evidence.Hours is { } hours)
        {
            parts.Add(string.Create(Culture, $"posted {hours:N0} {(Math.Round(hours) == 1 ? "hour" : "hours")} ago"));
        }

        if (evidence.Company is { } company)
        {
            parts.Add("company " + company);
        }

        return parts.Count == 0 ? NothingFound : string.Join("; ", parts);
    }

    private static string Title(TitleMatch title) => title.Fit switch
    {
        TitleFit.Strong => $"fits \"{title.Wanted}\"",
        TitleFit.Partial when title.Differed.Count > 0 => $"related to \"{title.Wanted}\" (differs: {string.Join(", ", title.Differed)})",
        TitleFit.Partial => $"related to \"{title.Wanted}\"",
        _ => "another kind of job",
    };

    private static string Level(LevelEvidence level)
    {
        var name = level.Level switch { "clevel" => "executive", "vp" => "vice president", var other => other };
        var steps = Math.Abs((long)level.StepsOutside);
        return steps == 0
            ? $"{name}: in your range"
            : string.Create(Culture, $"{name}: {steps} {(steps == 1 ? "step" : "steps")} {(level.StepsOutside > 0 ? "above" : "below")} your range");
    }

    // Rounded down, so pay just under the minimum never reads as all of it.
    private static string Share(double? ratio) =>
        ratio is { } share ? string.Create(Culture, $", {Math.Floor(Math.Round(share * 100, 6)):N0}% of your minimum") : "";
}
