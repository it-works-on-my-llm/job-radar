using System.Text;
using JobRadar.Sources.RichText;

namespace JobRadar.Sources.Tests;

public sealed class HtmlSanitizerTests
{
    private static readonly Uri _base = new("https://jobs.example.com/co/123");

    [Fact]
    public void TheWhitelistKeepsItsStructure() => Assert.Equal(
        """<h1>Title</h1><p>Intro <b>bold</b> and <i>it</i>.</p><ul><li><p>One <b>two</b></p></li><li><p>Nested</p><ol><li><p>A</p></li></ol></li></ul><q><p>Q</p></q><p><a href="https://jobs.example.com/apply">Apply</a> <code>x y</code></p>""",
        Clean("""
            <h1>Title</h1><p>Intro <b>bold</b> and <em>it</em>.</p>
            <ul><li>One <strong>two</strong></li><li>Nested<ol><li>A</li></ol></li></ul>
            <blockquote><p>Q</p></blockquote><p><a href="/apply">Apply</a> <code>x   y</code></p>
            """));

    [Theory]
    [InlineData("<script>secret()</script>")]
    [InlineData("<style>.secret{}</style>")]
    [InlineData("<iframe>secret</iframe>")]
    [InlineData("<noscript>secret</noscript>")]
    [InlineData("<template>secret</template>")]
    [InlineData("<svg><text>secret</text></svg>")]
    [InlineData("<math><mi>secret</mi></math>")]
    [InlineData("<form>secret</form>")]
    [InlineData("<input value=secret>")]
    [InlineData("<button>secret</button>")]
    [InlineData("<select><option>secret</option></select>")]
    [InlineData("<textarea>secret</textarea>")]
    [InlineData("<object>secret</object>")]
    [InlineData("<embed src=secret>")]
    public void DroppedElementsTakeTheirTextWithThem(string element)
    {
        var (document, report) = HtmlSanitizer.Sanitize($"keep {element}too", _base);

        Assert.Equal("<p>keep too</p>", Render(document));
        Assert.Equal(1, report.DroppedElements);
    }

    [Fact]
    public void TheHeadNeverAppears() =>
        Assert.Equal("<p>keep</p>", Clean("<html><head><title>secret</title><style>p{}</style></head><body><p>keep</p></body></html>"));

    [Theory]
    [InlineData("<div><span>one</span> <font>two</font></div><div>three</div><section>four</section>loose", "<p>one two</p><p>three</p><p>four</p><p>loose</p>")]
    [InlineData("<table><tr><th>Role</th><th>Pay</th></tr><tr><td>Dev</td><td> </td><td><b>$1</b></td></tr></table>", "<p>Role · Pay</p><p>Dev · $1</p>")]
    [InlineData("<h5>five</h5><h6>six</h6><h2>two</h2>", "<h4>five</h4><h4>six</h4><h2>two</h2>")]
    [InlineData("<p>  a \n\t b  <b> c </b> d<br>  e  </p><p> </p><p><b></b></p>", "<p>a b <b>c</b> d<br>e</p>")]
    [InlineData("<pre>  line 1\n    <b>line</b> 2</pre>", "<pre>  line 1\n    line 2</pre>")]
    [InlineData("<p>one<p>two</b></p></p><ul><li>a<li>b", "<p>one</p><p>two</p><ul><li><p>a</p></li><li><p>b</p></li></ul>")]
    [InlineData("<p>Café — 東京 🚀 naïve</p>", "<p>Café — 東京 🚀 naïve</p>")]
    [InlineData("<table><tr><td><p>Base</p><p>$100k</p></td><td>a<br>b</td></tr></table>", "<p>Base $100k · a b</p>")]
    [InlineData("<table><tr><td><p>Base</p>$100k</td></tr></table>", "<p>Base $100k</p>")]
    [InlineData("<div><b><div>one</div><div>two</div></b>three</div>", "<p><b>one two</b> three</p>")]
    [InlineData("<table><caption>Perks</caption><tr><td>Gym</td></tr></table>", "<p>Perks</p><p>Gym</p>")]
    [InlineData("<pre>a<br>b</pre>", "<pre>a\nb</pre>")]
    public void OtherElementsUnwrapAndTextIsNormalized(string html, string expected) => Assert.Equal(expected, Clean(html));

    [Theory]
    [InlineData("/jobs/1", "<a href=\"https://jobs.example.com/jobs/1\">t</a>")]
    [InlineData("//cdn.example.com/x", "<a href=\"https://cdn.example.com/x\">t</a>")]
    [InlineData(" http://other.example.com/x ", "<a href=\"http://other.example.com/x\">t</a>")]
    [InlineData("javascript:alert(1)", "t")]
    [InlineData("JaVaScRiPt:alert(1)", "t")]
    [InlineData("data:text/html,x", "t")]
    [InlineData("mailto:jobs@example.com", "t")]
    public void LinksAreAbsoluteHttpOrPlainText(string href, string expected) =>
        Assert.Equal($"<p>{expected}</p>", Clean($"""<p onclick="x()" style="color:red" class="c"><a href="{href}" onclick="evil()" class="k">t</a></p>"""));

    [Fact]
    public void DeepNestingFlattensIntoText()
    {
        var html = string.Concat(Enumerable.Repeat("<span>", 40)) + "deep <b>bold</b><script>x</script>";

        var (document, report) = HtmlSanitizer.Sanitize(html, _base);

        Assert.Equal("<p>deep bold</p>", Render(document));
        Assert.Equal((false, 1), (report.Truncated, report.DroppedElements));
    }

    [Theory]
    [InlineData(40)]
    [InlineData(HtmlSanitizer.MaxDepth)]
    public void DeepNestingKeepsBlockEdgesApart(int depth)
    {
        var (document, report) = HtmlSanitizer.Sanitize(string.Concat(Enumerable.Repeat("<span>", depth)) + "<div>a</div><div>b</div>", _base);

        Assert.Equal("<p>a b</p>", Render(document));
        Assert.False(report.Truncated);
    }

    [Fact]
    public void TheNodeLimitStopsAndKeepsWhatWasBuilt()
    {
        var (document, report) = HtmlSanitizer.Sanitize(string.Concat(Enumerable.Repeat("<p>x</p>", 25_000)), _base);

        Assert.True(report.Truncated);
        Assert.InRange(document.Blocks.Length, 9_000, HtmlSanitizer.MaxNodes / 2);
    }

    [Fact]
    public void InputOver2MiBIsCut()
    {
        var (document, report) = HtmlSanitizer.Sanitize("<p>" + new string('a', 3 * 1024 * 1024) + "</p>", _base);

        Assert.True(report.Truncated);
        Assert.Equal(HtmlSanitizer.MaxInputBytes - "<p>".Length, ((Text)((Paragraph)Assert.Single(document.Blocks)).Inlines[0]).Value.Length);
    }

    [Fact]
    public void SmallInputIsNotTruncated() => Assert.False(HtmlSanitizer.Sanitize("<p>a</p>", _base).Report.Truncated);

    private static string Clean(string html) => Render(HtmlSanitizer.Sanitize(html, _base).Document);

    internal static string Render(RichDocument document)
    {
        var text = new StringBuilder();
        foreach (var block in document.Blocks)
        {
            Block(block);
        }

        return text.ToString();

        void Block(Block block)
        {
            switch (block)
            {
                case Paragraph p: Wrap("p", () => Inlines(p.Inlines)); break;
                case Heading h: Wrap($"h{h.Level}", () => Inlines(h.Inlines)); break;
                case ListBlock l: Wrap(l.Ordered ? "ol" : "ul", () => l.Items.ToList().ForEach(i => Wrap("li", () => i.Blocks.ToList().ForEach(Block)))); break;
                case Blockquote q: Wrap("q", () => q.Blocks.ToList().ForEach(Block)); break;
                case Preformatted pre: text.Append("<pre>").Append(pre.Text).Append("</pre>"); break;
            }
        }

        void Inlines(IEnumerable<Inline> inlines)
        {
            foreach (var inline in inlines)
            {
                switch (inline)
                {
                    case Text t: text.Append(t.Value); break;
                    case Bold b: Wrap("b", () => Inlines(b.Inlines)); break;
                    case Italic i: Wrap("i", () => Inlines(i.Inlines)); break;
                    case Code c: text.Append("<code>").Append(c.Text).Append("</code>"); break;
                    case Link a: text.Append("<a href=\"").Append(a.Href.AbsoluteUri).Append("\">"); Inlines(a.Inlines); text.Append("</a>"); break;
                    case LineBreak: text.Append("<br>"); break;
                }
            }
        }

        void Wrap(string tag, Action inner)
        {
            text.Append('<').Append(tag).Append('>');
            inner();
            text.Append("</").Append(tag).Append('>');
        }
    }
}
