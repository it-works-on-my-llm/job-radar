namespace JobRadar.Sources.Tests;

public sealed class BoardInputTests
{
    private const string KeyCharacters = "A board key can only contain letters, digits and single hyphens between them.";

    [Theory]
    [InlineData("https://boards.greenhouse.io/acme", "greenhouse", "acme")]
    [InlineData("https://job-boards.greenhouse.io/acme-co/", "greenhouse", "acme-co")]
    [InlineData("HTTPS://Boards.Greenhouse.IO/AcmeCo?gh_src=x#top", "greenhouse", "acmeco")]
    [InlineData("http://boards.greenhouse.io/acme", "greenhouse", "acme")]
    [InlineData("https://boards-api.greenhouse.io/v1/boards/acme/jobs", "greenhouse", "acme")]
    [InlineData("https://boards-api.greenhouse.io/V1/Boards/Acme/Jobs/?content=true", "greenhouse", "acme")]
    [InlineData("https://jobs.lever.co/leverdemo", "lever", "leverdemo")]
    [InlineData("https://jobs.lever.co/LeverDemo/#jobs", "lever", "leverdemo")]
    [InlineData("https://api.lever.co/v0/postings/leverdemo?mode=json", "lever", "leverdemo")]
    [InlineData("https://jobs.eu.lever.co/acme", "lever-eu", "acme")]
    [InlineData("https://api.eu.lever.co/v0/postings/Acme/", "lever-eu", "acme")]
    [InlineData("https://jobs.ashbyhq.com/Ashby", "ashby", "ashby")]
    [InlineData("https://jobs.ashbyhq.com/ashby/?utm_source=x", "ashby", "ashby")]
    [InlineData("https://api.ashbyhq.com/posting-api/job-board/Ashby?includeCompensation=true", "ashby", "ashby")]
    [InlineData("  https://jobs.ashbyhq.com/acme-2  \n", "ashby", "acme-2")]
    public void AnAcceptedAddressGivesItsDefinitionAndLowercasedKey(string text, string definitionId, string key)
    {
        var board = BoardInput.Parse(text);

        Assert.Equal((definitionId, key, (string?)null), (board.DefinitionId, board.BoardKey, board.Reason));
    }

    [Theory]
    [InlineData("https://example.com/acme", BoardInput.NotABoardAddress)]
    [InlineData("https://greenhouse.io.example.com/acme", BoardInput.NotABoardAddress)]
    [InlineData("https://boards.greenhouse.io:8443/acme", BoardInput.NotABoardAddress)]
    [InlineData("boards.greenhouse.io/acme", BoardInput.NotABoardAddress)]
    [InlineData("https:boards.greenhouse.io/acme", BoardInput.NotABoardAddress)]
    [InlineData("https://boards.greenhouse.io/ac me", BoardInput.NotABoardAddress)]
    [InlineData(@"https://boards.greenhouse.io\acme", BoardInput.NotABoardAddress)]
    [InlineData("ftp://boards.greenhouse.io/acme", "Only http and https board addresses work.")]
    [InlineData("javascript:alert(1)", "Only http and https board addresses work.")]
    [InlineData("file:///etc/passwd", "Only http and https board addresses work.")]
    [InlineData("https://user:secret@boards.greenhouse.io/acme", "A board address can't contain a user name or password.")]
    [InlineData("https://boards.greenhouse.io@example.com/acme", "A board address can't contain a user name or password.")]
    [InlineData("https://@boards.greenhouse.io/acme", "A board address can't contain a user name or password.")]
    [InlineData("https://boards.greenhouse.io/other/../acme", "A board address can't contain . or .. in its path.")]
    [InlineData("https://jobs.lever.co/./acme", "A board address can't contain . or .. in its path.")]
    [InlineData("https://jobs.lever.co/%2E%2e/acme", "A board address can't contain . or .. in its path.")]
    [InlineData("https://boards.greenhouse.io/", "That Greenhouse address doesn't point to a board.")]
    [InlineData("https://boards.greenhouse.io/acme/jobs/123", "That Greenhouse address doesn't point to a board.")]
    [InlineData("https://boards-api.greenhouse.io/v1/boards/acme", "That Greenhouse address doesn't point to a board.")]
    [InlineData("https://jobs.lever.co//acme", "That Lever address doesn't point to a board.")]
    [InlineData("https://jobs.lever.co/acme//", "That Lever address doesn't point to a board.")]
    [InlineData("https://jobs.ashbyhq.com/acme_co", KeyCharacters)]
    [InlineData("https://jobs.ashbyhq.com/acme--co", KeyCharacters)]
    [InlineData("https://jobs.ashbyhq.com/-acme", KeyCharacters)]
    [InlineData("https://jobs.ashbyhq.com/acme%2Fco", KeyCharacters)]
    [InlineData("https://jobs.ashbyhq.com/\u212Acme", KeyCharacters)]
    [InlineData("", "Paste a board address or key.")]
    [InlineData(" \t\n", "Paste a board address or key.")]
    public void ARejectedAddressGivesItsReason(string text, string reason)
    {
        var board = BoardInput.Parse(text);

        Assert.Equal((null, null, reason), (board.DefinitionId, board.BoardKey, board.Reason));
        Assert.False(board.IsBoard);
    }

    [Fact]
    public void InputAndKeysAreCappedAtTheirLengths()
    {
        var longest = new string('a', 64);

        Assert.Equal(longest, BoardInput.Parse($"https://jobs.lever.co/{longest}").BoardKey);
        Assert.Equal("A board key can be at most 64 characters.", BoardInput.Parse($"https://jobs.lever.co/{longest}a").Reason);
        Assert.Equal("A board key can be at most 64 characters.", BoardInput.Parse(longest + "a", "lever").Reason);
        Assert.True(BoardInput.Parse("https://jobs.lever.co/acme?q=" + new string('x', 2_000 - 29)).IsBoard);
        Assert.Equal("That's too long to be a board address or key.", BoardInput.Parse("https://jobs.lever.co/acme?q=" + new string('x', 2_000 - 28)).Reason);
    }

    [Theory]
    [InlineData("acme", "greenhouse", "acme")]
    [InlineData(" Acme-Co ", "ashby", "acme-co")]
    [InlineData("LEVERDEMO", "lever", "leverdemo")]
    [InlineData("acme", "lever-eu", "acme")]
    public void ABareKeyWithItsTypeIsABoard(string text, string definitionId, string key)
    {
        var board = BoardInput.Parse(text, definitionId);

        Assert.Equal((definitionId, key), (board.DefinitionId, board.BoardKey));
        Assert.True(board.IsBoard);
    }

    [Theory]
    [InlineData("acme", null, "Choose the board type for this key.")]
    [InlineData("acme", "workday", "That board type isn't known.")]
    [InlineData("acme co", "greenhouse", KeyCharacters)]
    [InlineData("acme.co", "greenhouse", KeyCharacters)]
    [InlineData("acme-", "lever", KeyCharacters)]
    [InlineData("https://jobs.lever.co/acme", "ashby", "That address is a Lever board, not Ashby.")]
    [InlineData("https://jobs.lever.co/acme", "lever-eu", "That address is a Lever board, not Lever (EU).")]
    [InlineData("https://jobs.lever.co/acme", "workday", "That board type isn't known.")]
    public void ABareKeyNeedsAKnownTypeAndAnAddressMustMatchItsType(string text, string? definitionId, string reason)
    {
        Assert.Equal(reason, BoardInput.Parse(text, definitionId).Reason);
    }

    [Fact]
    public void AnAddressWithItsOwnTypeIsABoard()
    {
        var board = BoardInput.Parse("https://jobs.eu.lever.co/Acme", "lever-eu");

        Assert.Equal(("lever-eu", "acme"), (board.DefinitionId, board.BoardKey));
    }
}
