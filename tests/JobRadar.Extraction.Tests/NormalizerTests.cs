using JobRadar.Extraction.Text;

namespace JobRadar.Extraction.Tests;

// The fixed expected values are the cross-OS parity check: they run unchanged on every CI platform.
public sealed class NormalizerTests
{
    [Theory]
    [InlineData("Ｒｅｍｏｔｅ", "remote")]
    [InlineData("①", "1")]
    [InlineData("x²", "x2")]
    [InlineData("™", "tm")]
    [InlineData("Straße", "strasse")]
    [InlineData("STRASSE", "strasse")]
    [InlineData("GROẞ", "gross")]
    [InlineData("10\u201320", "10\u201320")]
    [InlineData("10\u201420", "10-20")]
    [InlineData("10\u221220", "10-20")]
    [InlineData("\u201CRemote\u201D \u2018ok\u2019 \u201Ea\u201F \u201Ab\u201B", "\"remote\" 'ok' \"a\" 'b'")]
    [InlineData("a\u00A0b\u2009c\u3000d", "a b c d")]
    [InlineData("a\u200Bb\u200Cc\u200Dd\uFEFFe", "abcde")]
    [InlineData("\u0130stanbul", "istanbul")]
    public void TextNormalizes(string original, string expected) => Assert.Equal(expected, Normalizer.Normalize(original).Text);

    [Fact]
    public void ALigatureMapsEveryCharacterToItsStart()
    {
        var n = Normalizer.Normalize("ﬁnance");
        Assert.Equal("finance", n.Text);
        Assert.Equal([0, 0, 1, 2, 3, 4, 5], n.Map);
    }

    [Fact]
    public void ComposedAndDecomposedLettersNormalizeAlikeAndMapToTheElementStart()
    {
        var (composed, decomposed) = (Normalizer.Normalize("café!"), Normalizer.Normalize("cafe\u0301!"));
        Assert.Equal(("café!", "café!"), (composed.Text, decomposed.Text));
        Assert.Equal([0, 1, 2, 3, 5], decomposed.Map);
    }

    [Fact]
    public void ARemovedCharacterLeavesAGapInTheMap()
    {
        var n = Normalizer.Normalize("a\u00ADb");
        Assert.Equal("ab", n.Text);
        Assert.Equal([0, 2], n.Map);
    }

    [Fact]
    public void AnUnpairedSurrogateBecomesAReplacementCharacter() => Assert.Equal("a\uFFFDb", Normalizer.Normalize("a\uD800b").Text);

    [Fact]
    public void ANarrowSpaceIsPlainButRememberedForGrouping()
    {
        var (narrow, plain) = (Normalizer.Normalize("5\u202F000"), Normalizer.Normalize("5 000 7\u20078"));
        Assert.Equal(("5 000", "5 000 7 8"), (narrow.Text, plain.Text));
        Assert.Equal([1], narrow.GroupSpaces);
        Assert.Equal([7], plain.GroupSpaces);
    }

    [Theory]
    [InlineData("café", "cafe")]
    [InlineData("smørrebrød", "smorrebrod")]
    [InlineData("łódź", "lodz")]
    [InlineData("encyclopædia", "encyclopaedia")]
    [InlineData("\u0131spanak", "ispanak")]
    [InlineData("đak œuvre þorn", "dak oeuvre thorn")]
    public void KeysFoldAccentsAndLetters(string normalized, string expected) => Assert.Equal(expected, Normalizer.FoldKey(normalized));
}
