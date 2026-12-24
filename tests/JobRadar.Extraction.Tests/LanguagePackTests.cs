using System.Security.Cryptography;
using System.Text;
using JobRadar.Extraction.Packs;

namespace JobRadar.Extraction.Tests;

public sealed class LanguagePackTests
{
    [Fact]
    public void TheEnglishPackLoads()
    {
        var pack = LanguagePack.English;
        Assert.Equal("en", pack.Language);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(EnglishBytes())), pack.ConfigVersion);
        Assert.Equal(64, pack.ConfigVersion.Length);
        Assert.All(pack.ConfigVersion, c => Assert.True(char.IsAsciiHexDigitLower(c) || char.IsAsciiDigit(c)));
        Assert.Equal(["entry", "level"], pack.Aliases.First(a => a.Tokens.Count == 2 && a.Level == "junior").Tokens);
    }

    [Theory]
    [InlineData("{ \"text\": \"staff\", \"level\": \"staff\"", "{ \"text\": \"staff\", \"level\": \"wizard\"", "aliases: 'staff' names 'wizard', which isn't a known level.")]
    [InlineData("\"text\": \"sr\"", "\"text\": \"Senior\"", "aliases: 'Senior' is listed twice.")]
    [InlineData("\"schemaVersion\": 1,", "\"schemaVersion\": 1, \"colour\": \"red\",", "'colour'")]
    [InlineData("\"schemaVersion\": 1,", "\"schemaVersion\": 2,", "schemaVersion must be 1.")]
    [InlineData("[\"remote\", \"hybrid\", \"onsite\", \"on-site\", \"in office\", \"in-office\"]", "[]", "workplaceWords must list at least one entry.")]
    [InlineData("\"text\": \"ops\"", "\"text\": \"RevOps\"", "expansions: 'RevOps' is listed twice.")]
    [InlineData("\"text\": \"ops\"", "\"text\": \"rev ops\"", "expansions: 'rev ops' must be one word.")]
    [InlineData("\"words\": \"operations\"", "\"words\": \"-\"", "expansions: 'ops' needs the words it stands for.")]
    [InlineData("\"text\": \"nursing\"", "\"text\": \"Accounting\"", "internFields: 'accounting' is listed twice.")]
    [InlineData("\"text\": \"nursing\"", "\"text\": \"home nursing\"", "internFields: 'home nursing' must be one word.")]
    [InlineData("\"words\": \"nurse\"", "\"words\": \"nurse aide\"", "internFields: 'nursing' needs the one word it leads to.")]
    [InlineData("\"levelModifiers\": [\"intern\"", "\"levelModifiers\": [\"wizard\"", "levelModifiers: 'wizard' isn't a known level.")]
    [InlineData("\"levelModifiers\": [\"intern\"", "\"levelModifiers\": [\"junior\"", "levelModifiers: 'junior' is listed twice.")]
    [InlineData("\"staff writer\"", "\"staff\"", "notLevels: 'staff' must be at least two words.")]
    [InlineData("\"staff writer\"", "\"Staff Nurse\"", "notLevels: 'Staff Nurse' is listed twice.")]
    public void ABrokenPackFailsWithAClearMessage(string find, string replace, string message)
    {
        var json = Encoding.UTF8.GetString(EnglishBytes());
        Assert.Contains(find, json, StringComparison.Ordinal);
        var error = Assert.Throws<InvalidDataException>(() => LanguagePack.Load(Encoding.UTF8.GetBytes(json.Replace(find, replace, StringComparison.Ordinal))));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    private static byte[] EnglishBytes()
    {
        using var stream = typeof(LanguagePack).Assembly.GetManifestResourceStream("JobRadar.Extraction.Packs.en.json")!;
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }
}
