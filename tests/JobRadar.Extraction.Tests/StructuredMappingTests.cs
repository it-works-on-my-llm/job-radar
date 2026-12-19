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
    public void ABrokenMappingFailsWithAClearMessage(string find, string replace, string message)
    {
        var json = Encoding.UTF8.GetString(MappingBytes());
        Assert.Contains(find, json, StringComparison.Ordinal);
        var error = Assert.Throws<InvalidDataException>(() => StructuredMapping.Load(Encoding.UTF8.GetBytes(json.Replace(find, replace, StringComparison.Ordinal))));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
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
        Assert.Equal(1, StructuredFields.ExtractorVersion);
    }

    private static byte[] MappingBytes()
    {
        using var stream = typeof(StructuredMapping).Assembly.GetManifestResourceStream("JobRadar.Extraction.Mappings.structured.json")!;
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }
}
