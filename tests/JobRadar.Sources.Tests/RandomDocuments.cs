using System.Collections.Immutable;
using JobRadar.Sources.RichText;

namespace JobRadar.Sources.Tests;

/// <summary>Seeded random documents for property tests: every node type, bounded depth, awkward text.</summary>
internal static class RandomDocuments
{
    private static readonly string[] _pieces = ["a", " ", "Café", "東京", "😀", "\n", "$100k", "<b>", "\0"];
    private static readonly Uri[] _hrefs = [new("https://example.com/a"), new("http://example.com/b?q=1&r=2"), new("https://例え.jp/パス")];

    public static RichDocument Generate(Random random) => new([.. Many(random, () => RandomBlock(random, 1))]);

    private static ImmutableArray<T> Many<T>(Random random, Func<T> make) => [.. Enumerable.Range(0, random.Next(4)).Select(_ => make())];

    private static Block RandomBlock(Random random, int depth) => (depth > 5 ? random.Next(2) * 4 : random.Next(5)) switch
    {
        0 => new Paragraph(Many(random, () => RandomInline(random, depth + 1))),
        1 => new Heading(random.Next(1, 5), Many(random, () => RandomInline(random, depth + 1))),
        2 => new ListBlock(random.Next(2) == 1, Many(random, () => new ListItem(Many(random, () => RandomBlock(random, depth + 1))))),
        3 => new Blockquote(Many(random, () => RandomBlock(random, depth + 1))),
        _ => new Preformatted(RandomText(random)),
    };

    private static Inline RandomInline(Random random, int depth) => (depth > 9 ? random.Next(3) : random.Next(6)) switch
    {
        0 => new Text(RandomText(random)),
        1 => new Code(RandomText(random)),
        2 => new LineBreak(),
        3 => new Bold(Many(random, () => RandomInline(random, depth + 1))),
        4 => new Italic(Many(random, () => RandomInline(random, depth + 1))),
        _ => new Link(_hrefs[random.Next(_hrefs.Length)], Many(random, () => RandomInline(random, depth + 1))),
    };

    private static string RandomText(Random random) => string.Concat(Enumerable.Range(0, random.Next(5)).Select(_ => _pieces[random.Next(_pieces.Length)]));
}
