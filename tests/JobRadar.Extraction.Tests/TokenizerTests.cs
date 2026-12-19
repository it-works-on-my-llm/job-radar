using System.Globalization;
using JobRadar.Extraction.Text;

namespace JobRadar.Extraction.Tests;

public sealed class TokenizerTests
{
    private const TokenKind W = TokenKind.Word, N = TokenKind.Number, S = TokenKind.Symbol;

    public static TheoryData<string, (string, TokenKind)[]> Cases => new()
    {
        {
            "Senior C# / .NET Developer (node.js, C++, CI/CD)",
            [("senior", W), ("c#", W), ("/", S), (".net", W), ("developer", W), ("(", S), ("node.js", W), (",", S), ("c++", W), (",", S), ("ci/cd", W), (")", S)]
        },
        { "$120,000 \u2013 $150,000", [("$", S), ("120,000", N), ("\u2013", S), ("$", S), ("150,000", N)] },
        { "5 000", [("5", N), ("000", N)] },
        { "5\u202F000", [("5 000", N)] },
        { "x86-64 and v1.2.3", [("x86-64", W), ("and", W), ("v1.2.3", W)] },
        { "e.g.", [("e.g", W), (".", S)] },
        { "3-5 years", [("3", N), ("-", S), ("5", N), ("years", W)] },
        { "$100-150k", [("$", S), ("100", N), ("-", S), ("150k", W)] },
        { "2020-2024 24/7", [("2020", N), ("-", S), ("2024", N), ("24", N), ("/", S), ("7", N)] },
        { "covid-19 node.js ci/cd e-commerce 10.0.405", [("covid-19", W), ("node.js", W), ("ci/cd", W), ("e-commerce", W), ("10.0.405", N)] },
        { ".NET Core, F#, a/b, python3", [(".net", W), ("core", W), (",", S), ("f#", W), (",", S), ("a/b", W), (",", S), ("python3", W)] },
        { "1.5 1'000 64-bit 😀", [("1.5", N), ("1'000", N), ("64", N), ("-", S), ("bit", W), ("😀", S)] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void TextTokenizes(string original, (string, TokenKind)[] expected)
    {
        var text = Normalizer.Normalize(original);
        Assert.Equal(expected, Tokenizer.Tokenize(text).Select(t => (text.Text.Substring(t.Start, t.Length), t.Kind)));
    }

    [Fact]
    public void EveryTokenMapsBackIntoTheOriginalInOrder()
    {
        string[] pieces = ["ﬁ", "cafe\u0301", "😀", "👩\u200D💻", "Ｒｅｍｏｔｅ", "C#", "C++", ".NET", " ", "\u202F", "1,000", "Straße", "İ", "\u00AD", "x²", "①", "\u2014", "(", "a", "7", "ǅ", "\u0301"];
        var random = new Random(17);
        for (var round = 0; round < 500; round++)
        {
            var original = string.Concat(Enumerable.Range(0, random.Next(1, 12)).Select(_ => pieces[random.Next(pieces.Length)]));
            var text = Normalizer.Normalize(original);
            var starts = StringInfo.ParseCombiningCharacters(original).ToHashSet();
            // Non-decreasing: tokens from one element, such as the two emoji of a ZWJ sequence once the
            // joiner is removed, share its start.
            var previous = 0;
            foreach (var token in Tokenizer.Tokenize(text))
            {
                var (first, last) = (text.Map[token.Start], text.Map[token.Start + token.Length - 1]);
                Assert.True(first >= previous && last >= first && last < original.Length, $"{Escape(original)} -> {Escape(text.Text)} [{string.Join(",", text.Map)}]: {token}");
                Assert.Contains(first, starts);
                previous = first;
            }
        }
    }

    private static string Escape(string s) => string.Concat(s.Select(c => c < 128 ? c.ToString() : $"\\u{(int)c:X4}"));
}
