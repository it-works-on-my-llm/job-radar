namespace JobRadar.App;

public enum SaveRulesOutcome
{
    /// <summary>A new version was stored and is active.</summary>
    Saved,

    /// <summary>The active version has the same text, so nothing was stored.</summary>
    Unchanged,

    /// <summary>The rules aren't valid, so nothing was stored.</summary>
    Rejected,
}

/// <summary>What saving rules did; Errors has one entry per problem when they were rejected, otherwise it's empty.</summary>
public sealed record SaveRulesResult(SaveRulesOutcome Outcome, IReadOnlyList<string> Errors);
