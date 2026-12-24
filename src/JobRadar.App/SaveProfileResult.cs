namespace JobRadar.App;

public enum SaveProfileOutcome
{
    /// <summary>The profile was stored and is in use.</summary>
    Saved,

    /// <summary>The profile in use says the same, so nothing was stored.</summary>
    Unchanged,

    /// <summary>The profile isn't valid, so nothing was stored.</summary>
    Rejected,
}

/// <summary>What saving a profile did; Errors has one entry per problem when it was rejected, otherwise it's empty.</summary>
public sealed record SaveProfileResult(SaveProfileOutcome Outcome, IReadOnlyList<string> Errors);
