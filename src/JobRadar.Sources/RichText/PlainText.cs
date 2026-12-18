using System.Collections.Immutable;
using System.Text;

namespace JobRadar.Sources.RichText;

public enum TextBlockKind
{
    Paragraph,
    Heading,
    Preformatted,
}

/// <summary>
/// A span of a <see cref="TextBlock"/>'s text that came from one Text or Code node, or from the whole
/// Preformatted block. Start and Length count UTF-16 code units. NodePath is the child indices within the
/// block's inlines, down through Bold, Italic and Link; it is empty for a Preformatted block.
/// </summary>
public sealed record TextRun(int Start, int Length, ImmutableArray<int> NodePath);

/// <summary>
/// The plain text of one paragraph, heading or preformatted block. Path is the child indices from the document
/// root through Blocks, list Items and their Blocks. ListDepth is 0 outside lists and 1 in a top-level item.
/// A line break is "\n" in Text and belongs to no run. Offsets count UTF-16 code units.
/// </summary>
public sealed record TextBlock(
    ImmutableArray<int> Path,
    TextBlockKind Kind,
    int HeadingLevel,
    int ListDepth,
    string Text,
    ImmutableArray<TextRun> Runs)
{
    /// <summary>The node holding the character at <paramref name="offset"/> and the offset within it, or null.</summary>
    public (ImmutableArray<int> NodePath, int Offset)? Locate(int offset)
    {
        var (low, high) = (0, Runs.Length - 1);
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            var run = Runs[middle];
            if (offset < run.Start)
            {
                high = middle - 1;
            }
            else if (offset >= run.Start + run.Length)
            {
                low = middle + 1;
            }
            else
            {
                return (run.NodePath, offset - run.Start);
            }
        }

        return null;
    }
}

/// <summary>Flattens a description into plain-text blocks that keep a map back to the tree.</summary>
public static class PlainText
{
    /// <summary>One block per Paragraph, Heading and Preformatted, in document order.</summary>
    public static ImmutableArray<TextBlock> Flatten(RichDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var result = ImmutableArray.CreateBuilder<TextBlock>();
        Blocks(document.Blocks, [], 0, result);
        return result.ToImmutable();
    }

    /// <summary>
    /// The Block at <paramref name="blockPath"/>, or the Inline at <paramref name="nodePath"/> within it; null
    /// when any index is out of range. Block and Inline share no base type, so callers pattern-match the result.
    /// </summary>
    public static object? Resolve(RichDocument document, ImmutableArray<int> blockPath, ImmutableArray<int> nodePath)
    {
        ArgumentNullException.ThrowIfNull(document);
        var (blocks, at) = (document.Blocks, 0);
        while (In(blocks, blockPath, at))
        {
            var block = blocks[blockPath[at++]];
            if (at == blockPath.Length)
            {
                return nodePath.IsDefaultOrEmpty ? block : Node(block, nodePath);
            }

            switch (block)
            {
                case Blockquote q:
                    blocks = q.Blocks;
                    break;
                case ListBlock l when In(l.Items, blockPath, at):
                    blocks = l.Items[blockPath[at++]].Blocks;
                    break;
                default:
                    return null;
            }
        }

        return null;
    }

    private static Inline? Node(Block block, ImmutableArray<int> nodePath)
    {
        var inlines = block switch
        {
            Paragraph p => p.Inlines,
            Heading h => h.Inlines,
            _ => [],
        };
        Inline? node = null;
        foreach (var index in nodePath)
        {
            if ((uint)index >= (uint)inlines.Length)
            {
                return null;
            }

            node = inlines[index];
            inlines = node switch
            {
                Bold b => b.Inlines,
                Italic i => i.Inlines,
                Link a => a.Inlines,
                _ => [],
            };
        }

        return node;
    }

    private static bool In<T>(ImmutableArray<T> items, ImmutableArray<int> path, int at) =>
        !path.IsDefault && at < path.Length && (uint)path[at] < (uint)items.Length;

    private static void Blocks(ImmutableArray<Block> blocks, ImmutableArray<int> path, int listDepth, ImmutableArray<TextBlock>.Builder result)
    {
        for (var i = 0; i < blocks.Length; i++)
        {
            var at = path.Add(i);
            switch (blocks[i])
            {
                case Paragraph p:
                    result.Add(FromInlines(at, TextBlockKind.Paragraph, 0, listDepth, p.Inlines));
                    break;
                case Heading h:
                    result.Add(FromInlines(at, TextBlockKind.Heading, h.Level, listDepth, h.Inlines));
                    break;
                case Preformatted pre:
                    result.Add(new(at, TextBlockKind.Preformatted, 0, listDepth, pre.Text, pre.Text.Length > 0 ? [new(0, pre.Text.Length, [])] : []));
                    break;
                case Blockquote q:
                    Blocks(q.Blocks, at, listDepth, result);
                    break;
                case ListBlock l:
                    for (var item = 0; item < l.Items.Length; item++)
                    {
                        Blocks(l.Items[item].Blocks, at.Add(item), listDepth + 1, result);
                    }

                    break;
            }
        }
    }

    private static TextBlock FromInlines(ImmutableArray<int> path, TextBlockKind kind, int level, int listDepth, ImmutableArray<Inline> inlines)
    {
        var text = new StringBuilder();
        var runs = ImmutableArray.CreateBuilder<TextRun>();
        Inlines(inlines, [], text, runs);
        return new(path, kind, level, listDepth, text.ToString(), runs.ToImmutable());
    }

    private static void Inlines(ImmutableArray<Inline> inlines, ImmutableArray<int> nodePath, StringBuilder text, ImmutableArray<TextRun>.Builder runs)
    {
        for (var i = 0; i < inlines.Length; i++)
        {
            var at = nodePath.Add(i);
            switch (inlines[i])
            {
                case Text t:
                    Leaf(t.Value, at, text, runs);
                    break;
                case Code c:
                    Leaf(c.Text, at, text, runs);
                    break;
                case LineBreak:
                    text.Append('\n');
                    break;
                case Bold b:
                    Inlines(b.Inlines, at, text, runs);
                    break;
                case Italic it:
                    Inlines(it.Inlines, at, text, runs);
                    break;
                case Link a:
                    Inlines(a.Inlines, at, text, runs);
                    break;
            }
        }
    }

    private static void Leaf(string value, ImmutableArray<int> at, StringBuilder text, ImmutableArray<TextRun>.Builder runs)
    {
        if (value.Length > 0)
        {
            runs.Add(new(text.Length, value.Length, at));
            text.Append(value);
        }
    }
}
