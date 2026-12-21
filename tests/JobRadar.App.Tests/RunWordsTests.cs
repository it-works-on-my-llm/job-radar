using JobRadar.App.ViewModels;
using JobRadar.Sources;
using JobRadar.Sources.Http;

namespace JobRadar.App.Tests;

public sealed class RunWordsTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void EachRunStateHasItsWords()
    {
        Assert.Equal("Not fetched yet", RunWords.LastRun(null, _now));
        Assert.Equal("Fetched 12 min ago \u00b7 34 postings", RunWords.LastRun(Run(true, 34, StopReason.EmptyPage, null, 200), _now));
        Assert.Equal("Fetched 3 h ago \u00b7 1 posting", RunWords.LastRun(Run(true, 1, StopReason.SinglePage, null, 200) with { FinishedAt = _now.AddHours(-3) }, _now));
        Assert.Equal("No changes since the last fetch", RunWords.LastRun(Run(true, 0, StopReason.NotModified, null, 304) with { NotModified = true }, _now));
        Assert.Equal("Stopped early: the page limit was reached", RunWords.LastRun(Run(false, 5000, StopReason.MaxPages, null, 200), _now));
        Assert.Equal("Failed: the board wasn't found (HTTP 404)", RunWords.LastRun(Run(false, 0, StopReason.FailedPage, FetchOutcome.NotFound, 404), _now));
        Assert.Equal("Failed: the site took too long to answer", RunWords.LastRun(Run(false, 0, StopReason.FailedPage, FetchOutcome.Timeout, null), _now));
    }

    [Fact]
    public void EveryStopReasonAndOutcomeHasWords()
    {
        Assert.All(Enum.GetValues<StopReason>(), reason => Assert.False(string.IsNullOrEmpty(RunWords.Stop(reason)), $"{reason} has no words."));
        Assert.All(Enum.GetValues<FetchOutcome>(), outcome => Assert.False(string.IsNullOrEmpty(RunWords.Outcome(outcome)), $"{outcome} has no words."));
        Assert.Equal(Enum.GetValues<StopReason>().Length, Enum.GetValues<StopReason>().Select(RunWords.Stop).Distinct().Count());
        Assert.Equal(Enum.GetValues<FetchOutcome>().Length, Enum.GetValues<FetchOutcome>().Select(RunWords.Outcome).Distinct().Count());
    }

    private static LastRunStatus Run(bool complete, int postings, StopReason stop, FetchOutcome? failure, int? code) =>
        new(_now.AddMinutes(-12), complete, postings, false, stop, failure, code);
}
