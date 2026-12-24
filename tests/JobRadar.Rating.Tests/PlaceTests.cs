using System.Text;

namespace JobRadar.Rating.Tests;

public sealed class PlaceTests
{
    [Theory]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 2", "schemaVersion must be 1.")]
    [InlineData("\"OH\": \"Ohio\"", "\"OHI\": \"Ohio\"", "regions: 'OHI' must be two capital letters.")]
    [InlineData("\"OH\": \"Ohio\"", "\"OH\": \"Iowa\"", "regions: 'Iowa' is listed twice.")]
    [InlineData("\"AB\": \"Alberta\"", "\"AL\": \"Alberta\"", "regions: 'AL' is listed twice.")]
    [InlineData("\"country\": \"Canada\"", "\"country\": \"Atlantis\"", "regions: 'Atlantis' isn't a listed country.")]
    [InlineData("\"nyc\": \"New York\"", "\"nyc\": \"Gotham\"", "shortNames: 'nyc' stands for 'Gotham', which isn't listed.")]
    [InlineData("\"nyc\": \"New York\"", "\"N.Y.\": \"New York\"", "shortNames: 'N.Y.' must be one word in small letters.")]
    [InlineData("\"Zimbabwe\"", "\"Zambia\"", "countries: 'Zambia' is listed twice.")]
    [InlineData("\"worldwide\"", "\" \"", "notPlaces: a name is blank.")]
    [InlineData("\"notPlaces\"", "\"places\"", "'places'")]
    public void BrokenPlaceNamesFailWithAClearMessage(string find, string replace, string message)
    {
        using var stream = typeof(PlaceNames).Assembly.GetManifestResourceStream("JobRadar.Rating.Defaults.places.json");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var json = reader.ReadToEnd();
        Assert.Contains(find, json, StringComparison.Ordinal);
        PlaceNames.Load(Encoding.UTF8.GetBytes(json));
        var error = Assert.Throws<InvalidDataException>(() => PlaceNames.Load(Encoding.UTF8.GetBytes(json.Replace(find, replace, StringComparison.Ordinal))));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }
}
