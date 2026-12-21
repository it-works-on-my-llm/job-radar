using JobRadar.Data;
using JobRadar.Sources.Http;

namespace JobRadar.Sources.Tests;

public sealed class BoardStatusTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyDictionary<string, CompiledDefinition> _definitions = BuiltInDefinitions.Load();

    [Fact]
    public void ABoardThatNeverRanHasNoLastRunAndShowsItsKey()
    {
        var status = BoardStatus.From(new(Source("acme", null, SourceStatus.Active, starred: true), null), _definitions);

        Assert.Equal(new BoardStatus(7, "acme", "lever-eu", "Lever (EU)", "acme", true, true, null), status);
    }

    [Fact]
    public void ACompleteRunShowsItsTimeAndPostings()
    {
        var run = new FetchRunRecord(7, _t0, _t0.AddSeconds(30), 1, 18, 0, true, (int)StopReason.SinglePage, null, 200);

        var status = BoardStatus.From(new(Source("acme", "Acme", SourceStatus.Disabled, starred: false), run), _definitions);

        Assert.Equal(("Acme", false), (status.DisplayName, status.Enabled));
        Assert.Equal(new LastRunStatus(_t0.AddSeconds(30), true, 18, false, StopReason.SinglePage, null, 200), status.LastRun);
    }

    [Fact]
    public void AFailedRunShowsWhyItStoppedAndTheFailedFetch()
    {
        var failed = new FetchRunRecord(7, _t0, _t0.AddSeconds(5), 1, 0, 0, false, (int)StopReason.FailedPage, (int)FetchOutcome.NotFound, 404);
        var notModified = new FetchRunRecord(7, _t0, _t0.AddSeconds(1), 1, 0, 0, true, (int)StopReason.NotModified, null, 304);

        Assert.Equal(
            new LastRunStatus(_t0.AddSeconds(5), false, 0, false, StopReason.FailedPage, FetchOutcome.NotFound, 404),
            BoardStatus.From(new(Source("acme", null, SourceStatus.Active, false), failed), _definitions).LastRun);
        Assert.True(BoardStatus.From(new(Source("acme", null, SourceStatus.Active, false), notModified), _definitions).LastRun?.NotModified);
    }

    [Fact]
    public void AnUnloadedDefinitionShowsItsId()
    {
        var source = Source("acme", null, SourceStatus.Active, false) with { DefinitionId = "retired-ats" };

        Assert.Equal("retired-ats", BoardStatus.From(new(source, null), _definitions).DefinitionName);
    }

    private static SourceRow Source(string key, string? name, SourceStatus status, bool starred) =>
        new(7, "lever-eu", key, name, status, starred, null, null, _t0);
}
