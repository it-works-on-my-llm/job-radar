using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace JobRadar.Sources.RichText;

/// <summary>
/// Turns untrusted description HTML into a <see cref="RichDocument"/>. The parser runs without
/// scripting, styles or any loading. Only a small whitelist survives; never throws on input. Text is read
/// without invisible characters, and email addresses and phone numbers are replaced unless asked not to.
/// </summary>
public static class HtmlSanitizer
{
    public const int MaxInputBytes = 2 * 1024 * 1024;
    public const int MaxDepth = 32;
    public const int MaxNodes = 20_000;
    private const string CellSeparator = " · ";

    private static readonly FrozenSet<string> _dropped = FrozenSet.ToFrozenSet(
        ["script", "style", "iframe", "noscript", "template", "svg", "math", "form", "input", "button", "select", "textarea", "object", "embed", "head"]);

    // Unwrapped like any unknown element, but they still separate paragraphs.
    private static readonly FrozenSet<string> _breaks = FrozenSet.ToFrozenSet(
        ["div", "section", "article", "header", "footer", "main", "nav", "aside", "address", "figure", "figcaption", "dl", "dt", "dd", "hr", "center", "details", "summary", "fieldset", "caption"]);

    // Their edges separate words wherever text is gathered without structure.
    private static readonly FrozenSet<string> _blockLevel = FrozenSet.ToFrozenSet(
        ["p", "li", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "blockquote", "pre", "table", "tr", "td", "th", .. _breaks]);

    // Bidi overrides and isolates, zero-width spaces, word joiners, byte order marks and other controls. Tab, LF,
    // CR and FF stay for whitespace handling; ZWNJ, ZWJ, LRM, RLM and the soft hyphen stay as real text.
    private static readonly SearchValues<char> _invisible = SearchValues.Create([
        .. Chars(0x00, 0x08), '\u000B', .. Chars(0x0E, 0x1F), .. Chars(0x7F, 0x9F), '\u200B', '\u2060', '\uFEFF', .. Chars(0x202A, 0x202E), .. Chars(0x2066, 0x2069)]);

    public static (RichDocument Document, SanitizeReport Report) Sanitize(string html, Uri baseUrl, bool stripContacts = true)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        var (input, cut) = Cut(html ?? "");
        var walker = new Walker(baseUrl);
#pragma warning disable CA1031 // Never throw on input: a parser or walker surprise keeps what was built.
        try
        {
            var parser = new HtmlParser(new HtmlParserOptions { IsScripting = false });
            using var document = parser.ParseDocument(input);
            if (document.Body is { } body)
            {
                walker.Blocks(body.ChildNodes, walker.Root, 1);
            }
        }
        catch (Exception)
        {
            walker.Truncated = true;
        }
#pragma warning restore CA1031

        walker.Root.Flush();
        var tree = new RichDocument([.. walker.Root.Blocks]);
        var (stripped, removed, timedOut) = stripContacts ? ContactStripper.Strip(tree) : (tree, 0, false);
        return (stripped, new(cut || walker.Truncated || timedOut, walker.Dropped, removed));
    }

    private static IEnumerable<char> Chars(int first, int last) => Enumerable.Range(first, last - first + 1).Select(c => (char)c);

    private static string Visible(string text) =>
        text.AsSpan().ContainsAny(_invisible) ? string.Concat(text.Where(c => !_invisible.Contains(c))) : text;

    /// <summary>Cuts at 2 MiB of UTF-8, never inside a surrogate pair.</summary>
    private static (string, bool) Cut(string html)
    {
        if (html.Length <= MaxInputBytes / 3 || Encoding.UTF8.GetByteCount(html) <= MaxInputBytes)
        {
            return (html, false);
        }

        var (bytes, end) = (0, 0);
        while (end < html.Length)
        {
            var width = char.IsHighSurrogate(html[end]) && end + 1 < html.Length ? 2 : 1;
            var size = width == 2 ? 4 : html[end] < 0x80 ? 1 : html[end] < 0x800 ? 2 : 3;
            if (bytes + size > MaxInputBytes)
            {
                break;
            }

            (bytes, end) = (bytes + size, end + width);
        }

        return (html[..end], true);
    }

    private sealed class Walker(Uri baseUrl)
    {
        private int _nodes;

        public BlockSink Root { get; } = new();

        public bool Truncated { get; set; }

        public int Dropped { get; private set; }

        public void Blocks(INodeList nodes, BlockSink sink, int depth)
        {
            foreach (var node in nodes)
            {
                if (!Count())
                {
                    return;
                }

                if (node is IText text)
                {
                    sink.Inlines.Append(Visible(text.Data));
                }
                else if (node is IElement element)
                {
                    Block(element, sink, depth);
                }
            }
        }

        private void Block(IElement element, BlockSink sink, int depth)
        {
            var name = element.LocalName;
            if (_dropped.Contains(name))
            {
                Dropped++;
                return;
            }

            if (depth > MaxDepth)
            {
                sink.Inlines.Append(TextOf(element));
                return;
            }

            switch (name)
            {
                case "p" or "li":
                    sink.Flush();
                    Blocks(element.ChildNodes, sink, depth + 1);
                    sink.Flush();
                    break;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    sink.Flush();
                    sink.HeadingLevel = Math.Min(name[1] - '0', 4);
                    Blocks(element.ChildNodes, sink, depth + 1);
                    sink.Flush();
                    sink.HeadingLevel = 0;
                    break;
                case "ul" or "ol":
                    sink.Flush();
                    var items = new List<ListItem>();
                    foreach (var child in element.Children)
                    {
                        var item = new BlockSink();
                        if (child.LocalName == "li")
                        {
                            Blocks(child.ChildNodes, item, depth + 1);
                        }
                        else
                        {
                            Block(child, item, depth + 1);
                        }

                        item.Flush();
                        if (item.Blocks.Count > 0)
                        {
                            items.Add(new([.. item.Blocks]));
                        }
                    }

                    sink.Add(items.Count > 0 ? new ListBlock(name == "ol", [.. items]) : null);
                    break;
                case "blockquote":
                    sink.Flush();
                    var quote = new BlockSink();
                    Blocks(element.ChildNodes, quote, depth + 1);
                    quote.Flush();
                    sink.Add(quote.Blocks.Count > 0 ? new Blockquote([.. quote.Blocks]) : null);
                    break;
                case "pre":
                    sink.Flush();
                    var literal = TextOf(element).Trim('\n');
                    sink.Add(literal.Length > 0 ? new Preformatted(literal) : null);
                    break;
                case "table" when element is IHtmlTableElement table:
                    sink.Flush();
                    var caption = table.Caption is { } c ? Collapse(TextOf(c)) : "";
                    sink.Add(caption.Length > 0 ? new Paragraph([new Text(caption)]) : null);
                    foreach (var row in table.Rows)
                    {
                        var cells = new InlineSink();
                        foreach (var cell in row.Cells.Select(TextOf).Select(Collapse).Where(c => c.Length > 0))
                        {
                            cells.Append(cells.IsEmpty ? cell : CellSeparator + cell);
                        }

                        sink.Add(cells.IsEmpty ? null : new Paragraph(cells.Build()));
                    }

                    break;
                default:
                    var isBreak = _breaks.Contains(name);
                    if (isBreak)
                    {
                        sink.Flush();
                    }

                    if (IsInline(name))
                    {
                        Inline(element, sink.Inlines, depth);
                    }
                    else
                    {
                        Blocks(element.ChildNodes, sink, depth + 1);
                    }

                    if (isBreak)
                    {
                        sink.Flush();
                    }

                    break;
            }
        }

        private static bool IsInline(string name) => name is "br" or "strong" or "b" or "em" or "i" or "code" or "a";

        /// <summary>Inside an inline element, block elements unwrap so a paragraph never splits mid-emphasis.</summary>
        private void Inlines(INodeList nodes, InlineSink sink, int depth)
        {
            foreach (var node in nodes)
            {
                if (!Count())
                {
                    return;
                }

                if (node is IText text)
                {
                    sink.Append(Visible(text.Data));
                }
                else if (node is IElement element)
                {
                    Inline(element, sink, depth);
                }
            }
        }

        private void Inline(IElement element, InlineSink sink, int depth)
        {
            var name = element.LocalName;
            if (_dropped.Contains(name))
            {
                Dropped++;
                return;
            }

            if (depth > MaxDepth)
            {
                sink.Append(TextOf(element));
                return;
            }

            switch (name)
            {
                case "br":
                    sink.Break();
                    break;
                case "strong" or "b":
                    sink.Open();
                    Inlines(element.ChildNodes, sink, depth + 1);
                    sink.Close(i => new Bold(i));
                    break;
                case "em" or "i":
                    sink.Open();
                    Inlines(element.ChildNodes, sink, depth + 1);
                    sink.Close(i => new Italic(i));
                    break;
                case "code":
                    sink.Code(Collapse(TextOf(element)));
                    break;
                case "a" when Href(element) is { } href:
                    sink.Open();
                    Inlines(element.ChildNodes, sink, depth + 1);
                    sink.Close(i => new Link(href, i));
                    break;
                default:
                    var spaced = _blockLevel.Contains(name);
                    if (spaced)
                    {
                        sink.Append(" ");
                    }

                    Inlines(element.ChildNodes, sink, depth + 1);
                    if (spaced)
                    {
                        sink.Append(" ");
                    }

                    break;
            }
        }

        private Uri? Href(IElement element) =>
            Uri.TryCreate(baseUrl, element.GetAttribute("href")?.Trim(), out var url) && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
                ? url
                : null;

        /// <summary>
        /// The text of a subtree without its dropped elements, walked without recursion. Line breaks and
        /// the edges of block-level elements, the root's included, become '\n'; null on the stack marks an end.
        /// </summary>
        private string TextOf(IElement root)
        {
            var text = new StringBuilder();
            var stack = new Stack<INode?>([root]);
            while (stack.TryPop(out var node))
            {
                if (node is null)
                {
                    text.Append('\n');
                }
                else if (!Count())
                {
                    break;
                }
                else if (node is IText t)
                {
                    text.Append(Visible(t.Data));
                }
                else if (node is IElement e && _dropped.Contains(e.LocalName))
                {
                    Dropped++;
                }
                else if (node is IElement { LocalName: "br" })
                {
                    text.Append('\n');
                }
                else
                {
                    if (node is IElement { LocalName: var name } && _blockLevel.Contains(name))
                    {
                        text.Append('\n');
                        stack.Push(null);
                    }

                    foreach (var child in node.ChildNodes.Reverse())
                    {
                        stack.Push(child);
                    }
                }
            }

            return text.ToString();
        }

        private bool Count()
        {
            if (++_nodes > MaxNodes)
            {
                Truncated = true;
            }

            return !Truncated;
        }

        private static string Collapse(string text)
        {
            var sink = new InlineSink();
            sink.Append(text);
            return sink.IsEmpty ? "" : ((Text)sink.Build()[0]).Value;
        }
    }

    /// <summary>Blocks being built, plus the paragraph or heading that loose inline content goes into.</summary>
    private sealed class BlockSink
    {
        public List<Block> Blocks { get; } = [];

        public InlineSink Inlines { get; private set; } = new();

        public int HeadingLevel { get; set; }

        public void Add(Block? block)
        {
            if (block is not null)
            {
                Blocks.Add(block);
            }
        }

        public void Flush()
        {
            if (!Inlines.IsEmpty)
            {
                Blocks.Add(HeadingLevel > 0 ? new Heading(HeadingLevel, Inlines.Build()) : new Paragraph(Inlines.Build()));
            }

            Inlines = new();
        }
    }

    /// <summary>Inline content with HTML whitespace collapsing: runs become one space, none at either end or after a break.</summary>
    private sealed class InlineSink
    {
        private readonly Stack<List<Inline>> _open = new([[]]);
        private readonly StringBuilder _text = new();
        private bool _pendingSpace;
        private bool _noSpace = true;

        public bool IsEmpty { get; private set; } = true;

        public void Append(string text)
        {
            foreach (var c in text)
            {
                if (c is ' ' or '\t' or '\n' or '\r' or '\f')
                {
                    _pendingSpace = !_noSpace;
                    continue;
                }

                if (_pendingSpace)
                {
                    _text.Append(' ');
                }

                _text.Append(c);
                (_pendingSpace, _noSpace, IsEmpty) = (false, false, false);
            }
        }

        public void Break()
        {
            if (!IsEmpty)
            {
                FlushText();
                _open.Peek().Add(new LineBreak());
            }

            (_pendingSpace, _noSpace) = (false, true);
        }

        public void Code(string text)
        {
            if (text.Length > 0)
            {
                EmitSpace();
                FlushText();
                _open.Peek().Add(new Code(text));
                (_noSpace, IsEmpty) = (false, false);
            }
        }

        public void Open()
        {
            EmitSpace();
            FlushText();
            _open.Push([]);
        }

        public void Close(Func<ImmutableArray<Inline>, Inline> wrap)
        {
            FlushText();
            var inner = _open.Pop();
            if (inner.Count > 0)
            {
                _open.Peek().Add(wrap([.. inner]));
            }
        }

        public ImmutableArray<Inline> Build()
        {
            FlushText();
            var top = _open.Peek();
            while (top is [.., LineBreak])
            {
                top.RemoveAt(top.Count - 1);
            }

            return [.. top];
        }

        // A space before an inline element goes outside it, with the text before.
        private void EmitSpace()
        {
            if (_pendingSpace)
            {
                _text.Append(' ');
                (_pendingSpace, _noSpace) = (false, true);
            }
        }

        private void FlushText()
        {
            if (_text.Length > 0)
            {
                _open.Peek().Add(new Text(_text.ToString()));
                _text.Clear();
            }
        }
    }
}
