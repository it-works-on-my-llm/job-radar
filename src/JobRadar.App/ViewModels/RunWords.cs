using System.Globalization;
using JobRadar.Sources;
using JobRadar.Sources.Http;

namespace JobRadar.App.ViewModels;

/// <summary>A board's last run in plain words, for the Sources page.</summary>
public static class RunWords
{
    public const string NotFetched = "Not fetched yet";

    public const string NoChanges = "No changes since the last fetch";

    /// <summary>
    /// "Fetched 12 min ago · 34 postings", "No changes since the last fetch", "Failed: … (HTTP 404)" when a fetch failed,
    /// "Stopped early: …" when the run didn't complete for another reason, or "Not fetched yet".
    /// </summary>
    public static string LastRun(LastRunStatus? run, DateTimeOffset now)
    {
        if (run is null)
        {
            return NotFetched;
        }

        if (run.NotModified)
        {
            return NoChanges;
        }

        if (run.Complete)
        {
            var postings = run.Postings == 1 ? "1 posting" : string.Create(CultureInfo.CurrentCulture, $"{run.Postings:N0} postings");
            return $"Fetched {PostingRowViewModel.AgeText(now - run.FinishedAt)} ago \u00b7 {postings}";
        }

        if (run.Failure is { } failure)
        {
            var code = run.StatusCode is { } status ? string.Create(CultureInfo.InvariantCulture, $" (HTTP {status})") : "";
            return $"Failed: {Outcome(failure)}{code}";
        }

        return $"Stopped early: {Stop(run.StopReason)}";
    }

    /// <summary>Words for every outcome; null only for a value added without words, which a test catches.</summary>
    public static string? Outcome(FetchOutcome outcome) => outcome switch
    {
        FetchOutcome.Ok => "the page loaded",
        FetchOutcome.NotModified => "nothing changed",
        FetchOutcome.NotFound => "the board wasn't found",
        FetchOutcome.Blocked => "the site refused the request",
        FetchOutcome.ClientError => "the site rejected the request",
        FetchOutcome.ServerError => "the site had an error",
        FetchOutcome.Redirect => "the site sent the request elsewhere",
        FetchOutcome.OffHostRedirect => "the site sent the request to another site",
        FetchOutcome.TooManyRedirects => "too many redirects",
        FetchOutcome.TooLarge => "the answer was too large",
        FetchOutcome.Timeout => "the site took too long to answer",
        FetchOutcome.NetworkError => "the site couldn't be reached",
        FetchOutcome.BuildError => "the board's address couldn't be made",
        _ => null,
    };

    /// <summary>Words for every stop reason; null only for a value added without words, which a test catches.</summary>
    public static string? Stop(StopReason reason) => reason switch
    {
        StopReason.SinglePage => "the list was one page",
        StopReason.EmptyPage => "an empty page ended the list",
        StopReason.NoNext => "there was no next page",
        StopReason.NotModified => "nothing changed",
        StopReason.MaxPages => "the page limit was reached",
        StopReason.MaxRecords => "the posting limit was reached",
        StopReason.RepeatedPage => "the site sent the same page twice",
        StopReason.OffHostNext => "the next page was on another site",
        StopReason.ParseError => "the answer couldn't be read",
        StopReason.FailedPage => "a page didn't load",
        StopReason.UnsupportedPagination => "this board's paging isn't supported",
        _ => null,
    };
}
