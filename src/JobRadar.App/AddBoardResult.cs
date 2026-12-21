namespace JobRadar.App;

public enum AddBoardOutcome
{
    /// <summary>The board was added and its first fetch started.</summary>
    Added,

    /// <summary>The board was already tracked; nothing changed.</summary>
    AlreadyThere,

    /// <summary>The input isn't a board; Reason says why.</summary>
    Rejected,
}

/// <summary>What adding a board did: the board's id when added or already there, otherwise the reason.</summary>
public sealed record AddBoardResult(AddBoardOutcome Outcome, long? SourceId, string? Reason);
