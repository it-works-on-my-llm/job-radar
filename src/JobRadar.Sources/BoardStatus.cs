using JobRadar.Data;
using JobRadar.Sources.Http;

namespace JobRadar.Sources;

/// <summary>
/// A board's newest run: when it finished, whether it was complete, how many postings it saw (0 when Not Modified)
/// and, for one that wasn't complete, why it stopped and the first failed fetch, if a fetch failed, with its HTTP status
/// code when there was one.
/// </summary>
public sealed record LastRunStatus(
    DateTimeOffset FinishedAt, bool Complete, int Postings, bool NotModified, StopReason StopReason, FetchOutcome? Failure, int? StatusCode);

/// <summary>One board as the Sources page shows it. DefinitionName is the id when the definition isn't loaded.</summary>
public sealed record BoardStatus(
    long Id, string DisplayName, string DefinitionId, string DefinitionName, string BoardKey, bool Enabled, bool Starred, LastRunStatus? LastRun)
{
    private const int NotModified = 304;

    /// <summary>Reads a stored board and run; a board without a display name shows its key.</summary>
    public static BoardStatus From(SourceWithLastRun row, IReadOnlyDictionary<string, CompiledDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(definitions);
        var (source, run) = (row.Source, row.LastRun);
        var name = definitions.TryGetValue(source.DefinitionId, out var definition) ? definition.Definition.Name : null;
        return new(
            source.Id, source.DisplayName ?? source.BoardKey, source.DefinitionId, name ?? source.DefinitionId, source.BoardKey,
            source.Status == SourceStatus.Active, source.Starred,
            run is null ? null : new(run.FinishedAt, run.Complete, run.Postings, run.StatusCode == NotModified, (StopReason)run.StopReason, (FetchOutcome?)run.Failure, run.StatusCode));
    }
}
