using System.Text;

namespace JobRadar.Rating.Tests;

public sealed class ProfileTests
{
    private const string Full = """
        { "schemaVersion": 1, "titles": ["Marketing Director", "RN"], "avoidTitles": ["sales"], "levels": { "from": "junior", "to": "mid" },
          "workModes": ["remote"], "places": ["Springfield"], "pay": { "minimum": 70000, "currency": "USD", "period": "year" } }
        """;

    [Fact]
    public void ACompleteProfileLoads()
    {
        Assert.True(Profile.TryLoad(Bytes(Full), out var profile, out var errors));
        Assert.Empty(errors);
        Assert.Equal(["Marketing Director", "RN"], profile.Titles);
        Assert.Equal((new LevelRange("junior", "mid"), new MinimumPay(70000, "USD", "year")), (profile.Levels, profile.Pay));
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 1 }""")]
    [InlineData("""{ "schemaVersion": 1, "titles": [], "avoidTitles": [], "levels": {}, "workModes": [], "places": [], "pay": null }""")]
    public void EveryFieldIsOptional(string json)
    {
        Assert.True(Profile.TryLoad(Bytes(json), out var profile, out var errors));
        Assert.Empty(errors);
        Assert.Equal(1, profile.SchemaVersion);
    }

    [Fact]
    public void EveryProblemIsListed()
    {
        const string Json = """
            { "schemaVersion": 2, "titles": ["Nurse", " ", "nurse", "of the", null], "avoidTitles": ["-"], "levels": { "from": "senior", "to": "junior" },
              "workModes": ["remote", "office", "remote"], "places": ["Winston-Salem", "WINSTON SALEM"], "pay": { "minimum": 0, "currency": "usd", "period": "fortnight" } }
            """;
        Assert.False(Profile.TryLoad(Bytes(Json), out var profile, out var errors));
        Assert.Null(profile);
        Assert.Equal(
            [
                "/schemaVersion: must be 1.",
                "/titles/1: is blank.",
                "/titles/2: \"nurse\" is listed twice.",
                "/titles/4: is blank.",
                "/avoidTitles/0: is blank.",
                "/places/1: \"WINSTON SALEM\" is listed twice.",
                "/titles/3: doesn't name a job.",
                "/levels/from: \"senior\" is above \"junior\".",
                "/workModes/1: must be one of remote, hybrid, onsite.",
                "/workModes/2: \"remote\" is listed twice.",
                "/pay/minimum: must be more than 0.",
                "/pay/currency: must be a 3-letter uppercase currency code such as USD.",
                "/pay/period: must be year, month, week, day or hour.",
            ],
            errors);
    }

    [Theory]
    [InlineData(20, 50, 20, 100, 0)]
    [InlineData(21, 50, 20, 100, 1)]
    [InlineData(20, 51, 20, 100, 1)]
    [InlineData(20, 50, 21, 100, 1)]
    [InlineData(1, 1, 1, 101, 3)]
    public void ListsAndTextsHaveLimits(int titles, int avoid, int places, int length, int problems)
    {
        // Letters only, so that no title is just a number, and all different.
        List<string?> Texts(int count) => [.. Enumerable.Range(0, count).Select(i => $"Clerk {(char)('a' + (i / 26))}{(char)('b' + (i % 26))} ".PadRight(length, 'x'))];
        Assert.Equal(problems, Profile.Validate(new(1, Texts(titles), Texts(avoid), Places: Texts(places))).Count);
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 1, "colour": "red" }""", "colour")]
    [InlineData("""{ "schemaVersion": 1, "levels": { "above": "mid" } }""", "above")]
    [InlineData("""{ "schemaVersion": 1, "titles": "Nurse" }""", "$.titles")]
    [InlineData("null", "The profile is empty.")]
    [InlineData("{", "")]
    public void UnknownFieldsAndBadJsonAreRefused(string json, string message)
    {
        Assert.False(Profile.TryLoad(Bytes(json), out _, out var errors));
        Assert.Contains(message, Assert.Single(errors), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("intern", "wizard", "/levels/to")]
    [InlineData("staff", "vp", "/levels/from")]
    [InlineData("mid", "mid", null)]
    [InlineData("vp", null, null)]
    public void LevelRangesAreChecked(string? from, string? to, string? at)
    {
        var errors = Profile.Validate(new(1, Levels: new(from, to)));
        Assert.Equal(at, errors.SingleOrDefault()?.Split(':')[0]);
    }

    private static byte[] Bytes(string json) => Encoding.UTF8.GetBytes(json);
}
