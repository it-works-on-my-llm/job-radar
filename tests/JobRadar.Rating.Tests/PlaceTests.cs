using System.Text;

namespace JobRadar.Rating.Tests;

// Made-up places beside real states, provinces and countries, each result worked out from the rules by hand.
public sealed class PlaceTests
{
    [Theory]
    // By name or by code, in either direction.
    [InlineData("Ohio", "Columbus, OH")]
    [InlineData("oh", "Columbus, Ohio")]
    [InlineData("Columbus, OH", "Columbus")]
    [InlineData("Columbus, OH", "Ohio")]
    [InlineData("Columbus, OH", "Columbus, Ohio, United States")]
    [InlineData("Columbus, OH", "US-OH-Columbus")]
    [InlineData("Columbus, OH", "Columbus-OH")]
    [InlineData("Columbus, OH", "Columbus OH 43215")]
    [InlineData("Columbus, OH", "Hybrid - Columbus, OH")]
    [InlineData("Columbus, OH", "Columbus (Hybrid)")]
    [InlineData("columbus, oh", "Columbus, OH")]
    [InlineData("columbus oh", "Columbus, OH")]
    [InlineData("Columbus, OH, USA", "Columbus, OH")]
    [InlineData("columbus, oh, usa", "Columbus, OH")]
    [InlineData("Portland, or", "Portland, Oregon")]
    [InlineData("Washington, D.C.", "Washington, District of Columbia")]
    [InlineData("New York", "NYC")]
    [InlineData("New York", "Brooklyn, NY")]
    [InlineData("NYC", "New York; Springfield")]
    [InlineData("Toronto, ON", "Toronto, Ontario, Canada")]
    [InlineData("Toronto, ON", "Toronto Canada")]
    [InlineData("California", "San Jose, CA")]
    [InlineData("Winston-Salem", "Winston Salem, NC")]
    [InlineData("La Crosse", "La Crosse, WI")]
    [InlineData("St. John's", "St Johns, NL")]
    [InlineData("Springfield", "Shelbyville / Springfield | Ogdenville")]
    // A country itself, and whatever names it or one of its states.
    [InlineData("United States", "United States")]
    [InlineData("usa", "Columbus, OH, U.S.")]
    [InlineData("United States", "Columbus, OH")]
    [InlineData("Canada", "Montreal, QC")]
    [InlineData("Mexico", "Mexico City")]
    // Accents, other scripts and combining marks.
    [InlineData("Zurich", "Zürich, Switzerland")]
    [InlineData("Montréal, Québec", "Montreal, QC")]
    [InlineData("Québec", "Que\u0301bec City, QC")]
    [InlineData("東京", "東京, Japan")]
    [InlineData("Kraków", "Krakow / Łódź")]
    public void PlacesFit(string wanted, string location) => Assert.Null(Elsewhere([wanted], location));

    [Theory]
    [InlineData("Columbus, OH", "Columbus, GA")]
    [InlineData("Columbus, OH", "Columbus, Georgia")]
    [InlineData("Ohio", "Columbus")]
    [InlineData("Oregon", "Denver or Boulder")]
    [InlineData("Indiana", "Based in Springfield")]
    [InlineData("Virginia", "Charleston, WV")]
    [InlineData("Mexico", "Santa Fe, NM")]
    [InlineData("York", "New York")]
    [InlineData("La Crosse", "New Orleans, LA")]
    [InlineData("Canada", "San Jose, CA")]
    [InlineData("Toronto, ON", "On-site - Ottawa")]
    [InlineData("United States", "Toronto, ON")]
    [InlineData("東京", "大阪, Japan")]
    [InlineData("Zurich", "Zürichberg")]
    public void PlacesDontFit(string wanted, string location) => Assert.Equal([location], Elsewhere([wanted], location));

    [Theory]
    [InlineData("United States")]
    [InlineData("U.S.")]
    [InlineData("The Netherlands")]
    [InlineData("Remote - US")]
    [InlineData("Anywhere in the United States")]
    [InlineData("Hybrid or remote")]
    [InlineData("ON-SITE")]
    [InlineData("IN OFFICE")]
    [InlineData("Multiple Locations")]
    [InlineData("3 Locations")]
    [InlineData("EMEA / APAC")]
    [InlineData("Worldwide; North America")]
    [InlineData("---")]
    public void ALocationThatNamesNoPlaceIsUnknown(string location)
    {
        Assert.Null(Elsewhere(["Columbus"], location));

        // It says nothing against the others, and it isn't listed with them.
        Assert.Equal(["Denver, CO"], Elsewhere(["Columbus"], "Denver, CO", location));
        Assert.Null(Elsewhere(["Columbus"], location, "Columbus, OH"));
    }

    [Fact]
    public void AnyWantedPlaceAndAnyLocationWillDo()
    {
        Assert.Null(Elsewhere(["Springfield", "Ohio"], "Denver, CO", "Columbus, OH"));
        Assert.Equal(["Denver, CO", "Boulder, CO"], Elsewhere(["Springfield", "Ohio"], "Denver, CO", "Boulder, CO"));
    }

    [Theory]
    [InlineData("Anywhere")]
    [InlineData("remote, hybrid")]
    public void AProfileCantAskForNoPlace(string place)
    {
        Assert.Equal(["/places/1: doesn't name a place."], Profile.Validate(new(1, Places: ["Canada", place])));
        Assert.Empty(Profile.Validate(new(1, Places: ["Canada", "OH"])));
    }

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

    private static IReadOnlyList<string>? Elsewhere(string[] wanted, params string[] locations) =>
        CompiledProfile.Compile(new(1, Places: wanted)).Compare(new("Baker", "", null, "onsite", null, null, null, null, null) { Locations = locations }).ElsewhereIn;
}
