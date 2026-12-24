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
    // "LA" alone is Louisiana or Los Angeles, and what's around it can tell which.
    [InlineData("Los Angeles", "LA")]
    [InlineData("Los Angeles, CA", "LA")]
    [InlineData("Louisiana", "LA")]
    [InlineData("Lafayette, LA", "LA")]
    [InlineData("LA", "Los Angeles, CA")]
    [InlineData("la", "Los Angeles")]
    [InlineData("LA", "Lafayette, LA")]
    [InlineData("la", "Baton Rouge, Louisiana")]
    [InlineData("LA", "LA")]
    [InlineData("Los Angeles", "LA, CA")]
    [InlineData("Los Angeles", "LA, California, USA")]
    [InlineData("Los Angeles", "West LA, CA")]
    [InlineData("la, ca", "Los Angeles, CA")]
    [InlineData("LA, CA", "LA")]
    [InlineData("Louisiana", "Lafayette, LA")]
    [InlineData("lafayette, la", "Lafayette, Louisiana")]
    [InlineData("Los Angeles", "Greater LA Area")]
    [InlineData("LA area", "Los Angeles, CA")]
    [InlineData("Los Angeles", "Hybrid in LA")]
    [InlineData("Los Angeles", "NYC / LA")]
    [InlineData("Los Angeles", "Denver or LA")]
    [InlineData("La Jolla", "La Jolla, CA")]
    // Short names of cities, and words that only widen a place.
    [InlineData("San Francisco", "SF")]
    [InlineData("sf", "San Francisco, CA")]
    [InlineData("San Francisco", "SF Bay Area")]
    [InlineData("SF Bay Area", "San Francisco, CA")]
    [InlineData("Bay Area", "Bay Area, CA")]
    [InlineData("Columbus, OH", "Greater Columbus")]
    [InlineData("Greater Columbus", "Columbus, OH")]
    [InlineData("Columbus, OH", "Columbus Metro Area")]
    [InlineData("Columbus metropolitan area", "Columbus, OH")]
    [InlineData("Columbus, OH", "Downtown Columbus, Ohio")]
    [InlineData("Columbus, OH", "Columbus Office")]
    [InlineData("Columbus, OH", "Main Office - Columbus")]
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
    [InlineData("Los Angeles", "Lafayette, LA")]
    [InlineData("Los Angeles", "Baton Rouge LA")]
    [InlineData("LA, CA", "New Orleans, LA")]
    [InlineData("Lafayette, LA", "Los Angeles, CA")]
    [InlineData("Lafayette, LA", "LA, CA")]
    [InlineData("Louisiana", "LA, CA")]
    [InlineData("Louisiana", "Los Angeles")]
    [InlineData("LA", "La Crosse, WI")]
    [InlineData("Los Angeles", "La Jolla, CA")]
    [InlineData("Canada", "LA")]
    [InlineData("San Francisco", "Greater Columbus")]
    [InlineData("Columbus, OH", "Bay Area")]
    [InlineData("SF", "San Diego, CA")]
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
    [InlineData("Office")]
    [InlineData("Main Office")]
    [InlineData("Head office, United States")]
    [InlineData("Corporate Office")]
    [InlineData("Headquarters")]
    [InlineData("HQ")]
    [InlineData("Downtown")]
    [InlineData("Greater Metropolitan Area")]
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
    [InlineData("Main office")]
    [InlineData("Downtown area")]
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
    [InlineData("\"sf\": \"San Francisco\"", "\"sf\": \"San Fransisco\"", "shortNames: 'sf' stands for 'San Fransisco', which isn't listed.")]
    [InlineData("\"cities\": [\"Los Angeles\"", "\"cities\": [\"Georgia\", \"Los Angeles\"", "'Georgia' is listed twice.")]
    [InlineData("\"greater\"", "\"\"", "areaWords: a name is blank.")]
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
