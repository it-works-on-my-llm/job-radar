using JobRadar.Sources.Http;

namespace JobRadar.Sources.Tests;

public sealed class StoredNumberTests
{
    // These numbers are stored in fetch_run and must never change; new values get new numbers.
    [Fact]
    public void StopReasonNumbersArePinned() => Assert.Equal(
        ["SinglePage=0", "EmptyPage=1", "NoNext=2", "NotModified=3", "MaxPages=4", "MaxRecords=5",
         "RepeatedPage=6", "OffHostNext=7", "ParseError=8", "FailedPage=9", "UnsupportedPagination=10"],
        Enum.GetValues<StopReason>().Select(v => $"{v}={(int)v}"));

    // These numbers are stored in fetch_run and must never change; new values get new numbers.
    [Fact]
    public void FetchOutcomeNumbersArePinned() => Assert.Equal(
        ["Ok=0", "NotModified=1", "NotFound=2", "Blocked=3", "ClientError=4", "ServerError=5", "Redirect=6",
         "OffHostRedirect=7", "TooManyRedirects=8", "TooLarge=9", "Timeout=10", "NetworkError=11", "BuildError=12"],
        Enum.GetValues<FetchOutcome>().Select(v => $"{v}={(int)v}"));
}
