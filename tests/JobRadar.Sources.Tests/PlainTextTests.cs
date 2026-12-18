using System.Collections.Immutable;
using JobRadar.Sources.RichText;

namespace JobRadar.Sources.Tests;

public sealed class PlainTextTests
{
    private static readonly RichDocument _blocks = new([
        new Heading(2, [new Text("Role")]),
        new ListBlock(false, [
            new ListItem([new Paragraph([new Text("Rust")]), new ListBlock(true, [new ListItem([new Paragraph([new Text("async")])])])]),
            new ListItem([new Paragraph([new Text("Go")])]),
        ]),
        new Blockquote([new Heading(3, [new Text("Quote")])]),
        new Preformatted("a  b\nc"),
        new Paragraph([]),
    ]);

    // "Apply " + italic("now " + link(bold("here"))) + line break + code("x y") + an empty text.
    private static readonly RichDocument _inlines = new([new Paragraph([
        new Text("Apply "),
        new Italic([new Text("now "), new Link(new("https://example.com/apply"), [new Bold([new Text("here")])])]),
        new LineBreak(),
        new Code("x y"),
        new Text(""),
    ])]);

    [Fact]
    public void BlocksKeepTheirPathKindLevelAndListDepth() => Assert.Equal(
        [
            "0 Heading 2 0 Role [0+4@0]",
            "1.0.0 Paragraph 0 1 Rust [0+4@0]",
            "1.0.1.0.0 Paragraph 0 2 async [0+5@0]",
            "1.1.0 Paragraph 0 1 Go [0+2@0]",
            "2.0 Heading 3 0 Quote [0+5@0]",
            "3 Preformatted 0 0 a  b\\nc [0+6@]",
            "4 Paragraph 0 0  []",
        ],
        PlainText.Flatten(_blocks).Select(Describe));

    [Fact]
    public void InlinesConcatenateWithNestedNodePaths() => Assert.Equal(
        "0 Paragraph 0 0 Apply now here\\nx y [0+6@0,6+4@1.0,10+4@1.1.0.0,15+3@3]",
        Describe(Assert.Single(PlainText.Flatten(_inlines))));

    [Fact]
    public void AnEmptyDocumentHasNoBlocks() => Assert.Empty(PlainText.Flatten(new([])));

    [Theory]
    [InlineData(0, "0", 0)]
    [InlineData(5, "0", 5)]
    [InlineData(6, "1.0", 0)]
    [InlineData(10, "1.1.0.0", 0)]
    [InlineData(13, "1.1.0.0", 3)]
    [InlineData(15, "3", 0)]
    [InlineData(17, "3", 2)]
    [InlineData(14, null, 0)]
    [InlineData(-1, null, 0)]
    [InlineData(18, null, 0)]
    public void LocateMapsAnOffsetToItsNode(int offset, string? nodePath, int within)
    {
        var block = Assert.Single(PlainText.Flatten(_inlines));
        Assert.Equal(18, block.Text.Length);

        var found = block.Locate(offset);

        (string, int)? expected = nodePath is null ? null : (nodePath, within);
        (string, int)? actual = found is (var path, var at) ? (string.Join('.', path), at) : null;
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ResolveFindsBlocksAndInlinesOrNull()
    {
        Assert.Equal(new Text("here"), PlainText.Resolve(_inlines, [0], [1, 1, 0, 0]));
        Assert.IsType<Link>(PlainText.Resolve(_inlines, [0], [1, 1]));
        Assert.Equal(new Text("async"), PlainText.Resolve(_blocks, [1, 0, 1, 0, 0], [0]));
        Assert.Equal(new Preformatted("a  b\nc"), PlainText.Resolve(_blocks, [3], []));
        Assert.Null(PlainText.Resolve(_inlines, [0], [9]));
        Assert.Null(PlainText.Resolve(_inlines, [0], [0, 0]));
        Assert.Null(PlainText.Resolve(_inlines, [5], []));
        Assert.Null(PlainText.Resolve(_blocks, [1, 2, 0], []));
        Assert.Null(PlainText.Resolve(_blocks, [1, 0], []));
        Assert.Null(PlainText.Resolve(_blocks, [], []));
    }

    [Fact]
    public void ASanitizedWordMapsBackToItsNode()
    {
        var document = HtmlSanitizer.Sanitize("<h2>Role</h2><ul><li>Write <b>Rust</b> daily</li></ul>", new("https://jobs.example.com/")).Document;

        var item = PlainText.Flatten(document)[1];
        var found = item.Locate(item.Text.IndexOf("Rust", StringComparison.Ordinal));

        Assert.Equal(("1.0.0", 1, "Write Rust daily"), (string.Join('.', item.Path), item.ListDepth, item.Text));
        Assert.NotNull(found);
        Assert.Equal(0, found.Value.Offset);
        Assert.Equal(new Text("Rust"), PlainText.Resolve(document, item.Path, found.Value.NodePath));
    }

    [Fact]
    public void GeneratedDocumentsMapEveryRunBackToItsNode()
    {
        var random = new Random(1603);
        for (var i = 0; i < 1_000; i++)
        {
            var document = RandomDocuments.Generate(random);
            foreach (var block in PlainText.Flatten(document))
            {
                var source = PlainText.Resolve(document, block.Path, []);
                Assert.Equal(block.Kind.ToString(), source?.GetType().Name);

                var covered = new bool[block.Text.Length];
                var end = 0;
                foreach (var run in block.Runs)
                {
                    Assert.True(run.Start >= end && run.Length > 0, "runs ascend without overlap");
                    var node = PlainText.Resolve(document, block.Path, run.NodePath);
                    Assert.Equal(block.Text.Substring(run.Start, run.Length), node switch
                    {
                        Text t => t.Value,
                        Code c => c.Text,
                        Preformatted p => p.Text,
                        _ => null,
                    });
                    Array.Fill(covered, true, run.Start, run.Length);
                    end = run.Start + run.Length;
                }

                var gaps = Enumerable.Range(0, covered.Length).Where(at => !covered[at]).ToList();
                Assert.All(gaps, at => Assert.Equal('\n', block.Text[at]));
                Assert.Equal(LineBreaks(source), gaps.Count);
            }
        }
    }

    private static string Describe(TextBlock block) =>
        $"{string.Join('.', block.Path)} {block.Kind} {block.HeadingLevel} {block.ListDepth} {block.Text.Replace("\n", "\\n", StringComparison.Ordinal)} "
        + $"[{string.Join(',', block.Runs.Select(r => $"{r.Start}+{r.Length}@{string.Join('.', r.NodePath)}"))}]";

    private static int LineBreaks(object? block) => block switch
    {
        Paragraph p => LineBreaks(p.Inlines),
        Heading h => LineBreaks(h.Inlines),
        _ => 0,
    };

    private static int LineBreaks(ImmutableArray<Inline> inlines) => inlines.Sum(inline => inline switch
    {
        LineBreak => 1,
        Bold b => LineBreaks(b.Inlines),
        Italic i => LineBreaks(i.Inlines),
        Link a => LineBreaks(a.Inlines),
        _ => 0,
    });
}
