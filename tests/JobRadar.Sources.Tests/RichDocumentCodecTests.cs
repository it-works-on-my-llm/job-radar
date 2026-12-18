using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using JobRadar.Sources.RichText;

namespace JobRadar.Sources.Tests;

public sealed class RichDocumentCodecTests
{
    private static readonly RichDocument _everyNode = new([
        new Heading(1, [new Text("Title")]),
        new Heading(2, []),
        new Heading(3, [new Text("Three")]),
        new Heading(4, [new Italic([new Text("Small")])]),
        new Paragraph([new Text("Intro "), new Bold([new Text("bold "), new Italic([new Text("both")])]), new LineBreak(), new Code("x  y"),
            new Link(new("https://jobs.example.com/apply?ref=radar#form"), [new Text("Apply")])]),
        new Paragraph([]),
        new ListBlock(false, [new ListItem([new Paragraph([new Text("One")])]), new ListItem([]), new ListItem([new ListBlock(true, [new ListItem([new Preformatted("nested")])])])]),
        new Blockquote([new Paragraph([new Text("Quote")]), new Blockquote([])]),
        new Preformatted("  line 1\n    line 2"),
    ]);

    private static readonly Dictionary<string, RichDocument> _samples = new()
    {
        ["every node type"] = _everyNode,
        ["empty"] = new([]),
        ["unicode"] = new([
            new Paragraph([new Text("Café naïve — 東京"), new Text("ends in a pair 🚀")]),
            new Preformatted("😀"),
            new Paragraph([new Code("ü"), new Link(new("http://例え.jp/パス?q=é"), [new Text("リンク 🚀")])]),
        ]),
        ["nesting at 64"] = Nested(RichDocumentCodec.MaxDepth),
    };

    private static readonly string[] _pieces = ["a", " ", "Café", "東京", "😀", "\n", "$100k", "<b>", "\0"];
    private static readonly Uri[] _hrefs = [new("https://example.com/a"), new("http://example.com/b?q=1&r=2"), new("https://例え.jp/パス")];

    public static TheoryData<string> SampleNames => new(_samples.Keys);

    public static TheoryData<string, byte[]> Refused => new()
    {
        { "no bytes", [] },
        { "codec 0", [0, .. RichDocumentCodec.Encode(_everyNode)[1..]] },
        { "codec 2", [2, .. RichDocumentCodec.Encode(_everyNode)[1..]] },
        { "trailing compressed bytes", [.. RichDocumentCodec.Encode(_everyNode), 0] },
        { "format 0", Pack(0, 0) },
        { "format 2", Pack(2, 0) },
        { "block count past the end", Pack(1, 5) },
        { "string length past the end", Pack(1, 1, 5, 10, (byte)'a') },
        { "count over 32 bits", Pack(1, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01) },
        { "invalid UTF-8", Pack(1, 1, 5, 1, 0xFF) },
        { "overlong UTF-8", Pack(1, 1, 5, 2, 0xC0, 0x80) },
        { "UTF-8 surrogate", Pack(1, 1, 5, 3, 0xED, 0xA0, 0x80) },
        { "javascript link", Pack(LinkRaw("javascript:alert(1)")) },
        { "relative link", Pack(LinkRaw("/jobs/1")) },
        { "ftp link", Pack(LinkRaw("ftp://example.com/x")) },
        { "heading level 0", Pack(1, 1, 2, 0, 0) },
        { "heading level 5", Pack(1, 1, 2, 5, 0) },
        { "ordered byte 2", Pack(1, 1, 3, 2, 0) },
        { "unknown block tag", Pack(1, 1, 6) },
        { "inline tag as a block", Pack(1, 1, 16, 0) },
        { "block tag as an inline", Pack(1, 1, 1, 1, 1, 0) },
        { "nesting 65", Pack(NestedRaw(RichDocumentCodec.MaxDepth + 1)) },
        { "trailing bytes", Pack(1, 0, 0) },
    };

    [Theory]
    [MemberData(nameof(SampleNames))]
    public void HandWrittenDocumentsRoundTrip(string name) => RoundTrip(_samples[name]);

    [Fact]
    public void NestingOver64DoesNotEncode() =>
        Assert.Throws<ArgumentException>(() => RichDocumentCodec.Encode(Nested(RichDocumentCodec.MaxDepth + 1)));

    [Fact]
    public void GeneratedDocumentsRoundTripWithEqualHashes()
    {
        var random = new Random(1601);
        for (var i = 0; i < 1_000; i++)
        {
            RoundTrip(new([.. Many(random, () => RandomBlock(random, 1))]));
        }
    }

    [Fact]
    public void EncodingIsDeterministicAndOneCharacterChangesTheHash()
    {
        Assert.Equal(RichDocumentCodec.Encode(_everyNode), RichDocumentCodec.Encode(_everyNode));
        Assert.Equal(RichDocumentCodec.ContentHash(_everyNode), RichDocumentCodec.ContentHash(_everyNode));
        Assert.Equal(16, RichDocumentCodec.ContentHash(_everyNode).Length);
        Assert.Equal(Hash("Base $100k"), Hash("Base $100k"));
        Assert.NotEqual(Hash("Base $100k"), Hash("Base $100K"));

        static byte[] Hash(string text) => RichDocumentCodec.ContentHash(new([new Paragraph([new Text(text)])]));
    }

    [Fact]
    public void TheBinaryFormAndHashFollowTheFormatTable()
    {
        var document = new RichDocument([new Heading(2, [new Text("Hi")]), new Paragraph([new Link(new("https://a.example/"), [new Text("go")]), new LineBreak()])]);
        byte[] binary = [1, 2, 2, 2, 1, 16, .. Str("Hi"), 1, 2, 20, .. Str("https://a.example/"), 1, 16, .. Str("go"), 21];

        var stored = RichDocumentCodec.Encode(document);

        Assert.Equal(RichDocumentCodec.BrotliCodec, stored[0]);
        Assert.Equal(binary, Unpack(stored));
        Assert.Equal(SHA256.HashData(binary)[..16], RichDocumentCodec.ContentHash(document));
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void MalformedOrOverLimitBytesAreRefused(string why, byte[] stored)
    {
        Assert.False(RichDocumentCodec.TryDecode(stored, out var document), why);
        Assert.Null(document);
    }

    [Fact]
    public void TheEdgesOfEachRuleAreAccepted()
    {
        Assert.True(RichDocumentCodec.TryDecode(Pack(1, 0), out _));
        Assert.True(RichDocumentCodec.TryDecode(Pack(1, 1, 2, 4, 0), out _));
        Assert.True(RichDocumentCodec.TryDecode(Pack(LinkRaw("http://example.com/x")), out _));
        Assert.True(RichDocumentCodec.TryDecode(Pack(NestedRaw(RichDocumentCodec.MaxDepth)), out _));
    }

    [Fact]
    public void TheDecompressedSizeIsCappedAt8MiB()
    {
        var over = Pack(Preformatted(RichDocumentCodec.MaxDecodedBytes + 1));

        Assert.InRange(over.Length, 1, 64 * 1024);
        Assert.False(RichDocumentCodec.TryDecode(over, out _));
        Assert.True(RichDocumentCodec.TryDecode(Pack(Preformatted(RichDocumentCodec.MaxDecodedBytes)), out var atCap));
        Assert.Equal(RichDocumentCodec.MaxDecodedBytes - 7, ((Preformatted)Assert.Single(atCap.Blocks)).Text.Length);

        // Format, block count, tag, a 4-byte length, then text: `total` bytes in all.
        static byte[] Preformatted(int total)
        {
            var raw = new byte[total];
            raw.AsSpan().Fill((byte)'a');
            var length = total - 7;
            byte[] header = [1, 1, 5, (byte)(length | 0x80), (byte)((length >> 7) | 0x80), (byte)((length >> 14) | 0x80), (byte)(length >> 21)];
            header.CopyTo(raw, 0);
            return raw;
        }
    }

    [Fact]
    public void NestedHugeCountsDoNotReserveMemory()
    {
        // Just under the cap: format byte, then 8 blockquotes and an innermost invalid tag. Each level is a 4-byte
        // count claiming every byte left after it (N - 5k at level k), then its tag; zeros pad the rest.
        var binary = new byte[RichDocumentCodec.MaxDecodedBytes - 1];
        binary[0] = 1;
        for (var level = 1; level <= 9; level++)
        {
            var at = 1 + (5 * (level - 1));
            var count = binary.Length - (5 * level);
            byte[] entry = [(byte)(count | 0x80), (byte)((count >> 7) | 0x80), (byte)((count >> 14) | 0x80), (byte)(count >> 21), level <= 8 ? (byte)4 : (byte)0xFF];
            entry.CopyTo(binary, at);
        }

        var stored = Pack(binary);
        var before = GC.GetAllocatedBytesForCurrentThread();

        Assert.False(RichDocumentCodec.TryDecode(stored, out _));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000_000);
    }

    [Fact]
    public void TruncatedAndFlippedBytesNeverThrow()
    {
        var stored = RichDocumentCodec.Encode(_everyNode);
        var binary = Unpack(stored);
        for (var length = 0; length < stored.Length; length++)
        {
            Survives(stored[..length]);
        }

        for (var length = 0; length < binary.Length; length++)
        {
            Survives(Pack(binary[..length]));
        }

        var random = new Random(1602);
        for (var i = 0; i < 2_000; i++)
        {
            Survives(Flip(stored));
            Survives(Pack(Flip(binary)));
        }

        byte[] Flip(byte[] valid)
        {
            var bytes = valid.ToArray();
            bytes[random.Next(bytes.Length)] ^= (byte)(1 << random.Next(8));
            return bytes;
        }

        // Either false, or a document that is valid enough to encode again.
        static void Survives(byte[] bytes)
        {
            if (RichDocumentCodec.TryDecode(bytes, out var document))
            {
                RichDocumentCodec.Encode(document);
            }
        }
    }

    private static void RoundTrip(RichDocument document)
    {
        var stored = RichDocumentCodec.Encode(document);

        Assert.True(RichDocumentCodec.TryDecode(stored, out var copy));
        Assert.Equal(stored, RichDocumentCodec.Encode(copy));
        Assert.Equal(HtmlSanitizerTests.Render(document), HtmlSanitizerTests.Render(copy));
        Assert.Equal(RichDocumentCodec.ContentHash(document), RichDocumentCodec.ContentHash(copy));
    }

    /// <summary>A paragraph, bold inside bold, and text: <paramref name="depth"/> nodes deep.</summary>
    private static RichDocument Nested(int depth)
    {
        Inline inline = new Text("x");
        for (var i = 2; i < depth; i++)
        {
            inline = new Bold([inline]);
        }

        return new([new Paragraph([inline])]);
    }

    private static byte[] NestedRaw(int depth) =>
        [1, 1, 1, 1, .. Enumerable.Repeat<byte[]>([17, 1], depth - 2).SelectMany(b => b), 16, .. Str("x")];

    private static byte[] LinkRaw(string href) => [1, 1, 1, 1, 20, .. Str(href), 0];

    private static byte[] Str(string text) => [(byte)Encoding.UTF8.GetByteCount(text), .. Encoding.UTF8.GetBytes(text)];

    private static byte[] Pack(params byte[] binary)
    {
        var compressed = new byte[BrotliEncoder.GetMaxCompressedLength(binary.Length)];
        Assert.True(BrotliEncoder.TryCompress(binary, compressed, out var written, quality: 1, window: 22));
        return [RichDocumentCodec.BrotliCodec, .. compressed[..written]];
    }

    private static byte[] Unpack(byte[] stored)
    {
        var binary = new byte[1 << 20];
        Assert.True(BrotliDecoder.TryDecompress(stored.AsSpan(1), binary, out var written));
        return binary[..written];
    }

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
