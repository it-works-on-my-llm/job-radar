using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Structured;

namespace JobRadar.Extraction.Tests;

public sealed class StructuredMappingTests
{
    [Fact]
    public void TheMappingLoadsAndMapsBoardText()
    {
        var mapping = StructuredMapping.Default;
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(MappingBytes())), mapping.ConfigVersion);
        Assert.Equal(WorkplaceType.Onsite, mapping.MapWorkplace("On-Site"));
        Assert.Equal(EmploymentType.FullTime, mapping.MapEmploymentType("Full Time"));
        Assert.Equal(SalaryPeriod.Year, mapping.MapSalaryPeriod("per-year-salary"));
        Assert.Equal(WorkplaceType.Unknown, mapping.MapWorkplace("unspecified"));
        Assert.Null(mapping.MapEmploymentType("seasonal"));
    }

    [Theory]
    [InlineData("{ \"text\": \"hybrid\", \"value\": \"hybrid\" }", "{ \"text\": \"hybrid\", \"value\": \"sometimes\" }", "workplace: 'hybrid' maps to 'sometimes', which isn't a known value")]
    [InlineData("{ \"text\": \"wfh\"", "{ \"text\": \"Remote\"", "workplace: 'Remote' is listed twice.")]
    [InlineData("\"schemaVersion\": 1,", "\"schemaVersion\": 1, \"colour\": \"red\",", "'colour'")]
    [InlineData("\"schemaVersion\": 1,", "\"schemaVersion\": 2,", "schemaVersion must be 1.")]
    [InlineData("{ \"definition\": \"lever\",", "{ \"definition\": \"greenhouse\",", "postedDate: 'greenhouse' is listed twice.")]
    [InlineData("\"definition\": \"ashby\", \"confidence\": \"medium\"", "\"definition\": \"ashby\"", "postedDate: 'ashby' has no confidence.")]
    [InlineData("\"code\": \"JPY\"", "\"code\": \"jpy\"", "currencyMinorUnits: 'jpy' isn't three uppercase letters.")]
    [InlineData("\"code\": \"KRW\"", "\"code\": \"JPY\"", "currencyMinorUnits: 'JPY' is listed twice.")]
    [InlineData("{ \"code\": \"UYW\", \"digits\": 4 }", "{ \"code\": \"UYW\", \"digits\": 5 }", "currencyMinorUnits: 'UYW' has digits 5; digits must be 0 to 4.")]
    public void ABrokenMappingFailsWithAClearMessage(string find, string replace, string message)
    {
        var json = Encoding.UTF8.GetString(MappingBytes());
        Assert.Contains(find, json, StringComparison.Ordinal);
        var error = Assert.Throws<InvalidDataException>(() => StructuredMapping.Load(Encoding.UTF8.GetBytes(json.Replace(find, replace, StringComparison.Ordinal))));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("120000", "USD", 12000000L)]
    [InlineData("5000000", "JPY", 5000000L)]
    [InlineData("1.2345", "KWD", 1234L)]
    [InlineData("52.5", null, 5250L)]
    public void AmountsBecomeWholeMinorUnits(string amount, string? currency, long minor) =>
        Assert.Equal(minor, StructuredMapping.Default.ToMinorUnits(decimal.Parse(amount, CultureInfo.InvariantCulture), currency));

    [Fact]
    public void MinorUnitsFollowTheTableAndOverflowGivesNone()
    {
        var mapping = StructuredMapping.Default;
        Assert.Equal((0, 2, 3, 4, 2, 2), (mapping.MinorUnits("JPY"), mapping.MinorUnits("USD"), mapping.MinorUnits("KWD"), mapping.MinorUnits("CLF"), mapping.MinorUnits(null), mapping.MinorUnits("XYZ")));
        Assert.Null(mapping.ToMinorUnits(decimal.MaxValue, null));
    }

    [Fact]
    public void AnEmptySectionFails()
    {
        var error = Assert.Throws<InvalidDataException>(() => StructuredMapping.Load(
            Encoding.UTF8.GetBytes("""{ "schemaVersion": 1, "workplace": [], "employmentType": [{ "text": "a", "value": "contract" }] }""")));
        Assert.Contains("workplace must list at least one entry.", error.Message, StringComparison.Ordinal);
        Assert.Contains("salaryPeriod must list at least one entry.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheConfigVersionFollowsThePackAndTheMapping()
    {
        var version = StructuredFields.ConfigVersionOf(LanguagePack.English, StructuredMapping.Default);
        Assert.Equal(64, version.Length);
        Assert.All(version, c => Assert.True(char.IsAsciiHexDigitLower(c) || char.IsAsciiDigit(c)));
        var copy = StructuredMapping.Load([.. MappingBytes(), .. "\n"u8]);
        Assert.NotEqual(StructuredMapping.Default.ConfigVersion, copy.ConfigVersion);
        Assert.NotEqual(version, StructuredFields.ConfigVersionOf(LanguagePack.English, copy));
        Assert.Equal(2, StructuredFields.ExtractorVersion);
    }

    private static byte[] MappingBytes()
    {
        using var stream = typeof(StructuredMapping).Assembly.GetManifestResourceStream("JobRadar.Extraction.Mappings.structured.json")!;
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }
}
