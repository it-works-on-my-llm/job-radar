using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace JobRadar.Sources.RichText;

/// <summary>
/// Stores a <see cref="RichDocument"/> compactly: a codec byte, then the binary form compressed. Codec 1 is
/// Brotli at quality 11 and window 22, so the output is deterministic; codec bytes 0 and 2-255 are reserved.
/// </summary>
/// <remarks>
/// Binary form v1: a format byte (1), the block count, then the blocks. One tag byte per node. Counts and
/// lengths are unsigned LEB128 varints; strings are a varint byte length plus UTF-8. Tag numbers are fixed.
/// <code>
/// Tag  Node          After the tag
///   1  Paragraph     inline count, inlines
///   2  Heading       level byte (1-4), inline count, inlines
///   3  ListBlock     ordered byte (0 or 1), item count, then per item: block count, blocks
///   4  Blockquote    block count, blocks
///   5  Preformatted  string
///  16  Text          string
///  17  Bold          inline count, inlines
///  18  Italic        inline count, inlines
///  19  Code          string
///  20  Link          Href.AbsoluteUri as a string (http or https), inline count, inlines
///  21  LineBreak     nothing
/// </code>
/// </remarks>
public static class RichDocumentCodec
{
    public const byte BrotliCodec = 1;
    public const byte FormatVersion = 1;
    public const int MaxDecodedBytes = 8 * 1024 * 1024;
    public const int MaxDepth = 64;

    private const int BrotliQuality = 11;
    private const int BrotliWindow = 22;
    private const int ChunkBytes = 64 * 1024;
    private const byte ParagraphTag = 1, HeadingTag = 2, ListTag = 3, BlockquoteTag = 4, PreformattedTag = 5;
    private const byte TextTag = 16, BoldTag = 17, ItalicTag = 18, CodeTag = 19, LinkTag = 20, LineBreakTag = 21;

    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The stored form. Throws for a document the decoder would refuse, such as nesting over 64.</summary>
    public static byte[] Encode(RichDocument document)
    {
        var binary = Binary(document);
        var stored = new byte[1 + BrotliEncoder.GetMaxCompressedLength(binary.Length)];
        stored[0] = BrotliCodec;
        return BrotliEncoder.TryCompress(binary, stored.AsSpan(1), out var written, BrotliQuality, BrotliWindow)
            ? stored[..(1 + written)]
            : throw new InvalidOperationException("Brotli compression failed.");
    }

    /// <summary>The first 16 bytes of the SHA-256 of the uncompressed binary form: equal documents, equal hashes.</summary>
    public static byte[] ContentHash(RichDocument document) => SHA256.HashData(Binary(document))[..16];

    /// <summary>Decodes untrusted stored bytes. Never throws: anything malformed or over a limit gives false.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> stored, [NotNullWhen(true)] out RichDocument? document)
    {
        document = null;
        if (stored is not [BrotliCodec, .. var compressed] || Decompress(compressed) is not { } binary)
        {
            return false;
        }

        try
        {
            var reader = new Reader(binary);
            if (reader.Byte() != FormatVersion)
            {
                return false;
            }

            var blocks = reader.Blocks(1);
            if (!reader.AtEnd)
            {
                return false;
            }

            document = new(blocks);
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static byte[] Binary(RichDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var writer = new Writer();
        writer.Byte(FormatVersion);
        writer.Blocks(document.Blocks, 1);
        return writer.ToArray();
    }

    /// <summary>Decompresses in chunks and stops past the cap, so a small hostile payload never gets a large buffer.</summary>
    private static byte[]? Decompress(ReadOnlySpan<byte> source)
    {
        var output = new ArrayBufferWriter<byte>();
        var decoder = new BrotliDecoder();
        try
        {
            while (true)
            {
                var room = Math.Min(ChunkBytes, MaxDecodedBytes + 1 - output.WrittenCount);
                var status = decoder.Decompress(source, output.GetSpan(room)[..room], out var read, out var written);
                source = source[read..];
                output.Advance(written);
                if (output.WrittenCount > MaxDecodedBytes)
                {
                    return null;
                }

                if (status != OperationStatus.DestinationTooSmall)
                {
                    return status == OperationStatus.Done && source.IsEmpty ? output.WrittenSpan.ToArray() : null;
                }
            }
        }
        finally
        {
            decoder.Dispose();
        }
    }

    private sealed class Writer
    {
        private readonly ArrayBufferWriter<byte> _out = new();

        public byte[] ToArray() => _out.WrittenSpan.ToArray();

        public void Byte(byte value)
        {
            _out.GetSpan(1)[0] = value;
            _out.Advance(1);
        }

        public void Blocks(ImmutableArray<Block> blocks, int depth) => Many(blocks, block => Block(block, depth));

        private void Block(Block block, int depth)
        {
            CheckDepth(depth);
            switch (block)
            {
                case Paragraph p:
                    Byte(ParagraphTag);
                    Inlines(p.Inlines, depth + 1);
                    break;
                case Heading h:
                    Byte(HeadingTag);
                    Byte(h.Level is >= 1 and <= 4 ? (byte)h.Level : throw new ArgumentException("A heading level is 1 to 4.", nameof(block)));
                    Inlines(h.Inlines, depth + 1);
                    break;
                case ListBlock l:
                    Byte(ListTag);
                    Byte(l.Ordered ? (byte)1 : (byte)0);
                    Many(l.Items, item => Blocks(item.Blocks, depth + 1));
                    break;
                case Blockquote q:
                    Byte(BlockquoteTag);
                    Blocks(q.Blocks, depth + 1);
                    break;
                case Preformatted pre:
                    Byte(PreformattedTag);
                    String(pre.Text);
                    break;
                default:
                    throw new ArgumentException($"Unknown block {block.GetType().Name}.", nameof(block));
            }
        }

        private void Inlines(ImmutableArray<Inline> inlines, int depth) => Many(inlines, inline => Inline(inline, depth));

        private void Inline(Inline inline, int depth)
        {
            CheckDepth(depth);
            switch (inline)
            {
                case Text t:
                    Byte(TextTag);
                    String(t.Value);
                    break;
                case Bold b:
                    Byte(BoldTag);
                    Inlines(b.Inlines, depth + 1);
                    break;
                case Italic i:
                    Byte(ItalicTag);
                    Inlines(i.Inlines, depth + 1);
                    break;
                case Code c:
                    Byte(CodeTag);
                    String(c.Text);
                    break;
                case Link a:
                    Byte(LinkTag);
                    String(a.Href.AbsoluteUri);
                    Inlines(a.Inlines, depth + 1);
                    break;
                case LineBreak:
                    Byte(LineBreakTag);
                    break;
                default:
                    throw new ArgumentException($"Unknown inline {inline.GetType().Name}.", nameof(inline));
            }
        }

        private static void CheckDepth(int depth)
        {
            if (depth > MaxDepth)
            {
                throw new ArgumentException($"Nesting is limited to {MaxDepth} levels.");
            }
        }

        private void Many<T>(ImmutableArray<T> items, Action<T> write)
        {
            Count(items.Length);
            foreach (var item in items)
            {
                write(item);
            }
        }

        private void Count(int value)
        {
            var v = (uint)value;
            for (; v >= 0x80; v >>= 7)
            {
                Byte((byte)(v | 0x80));
            }

            Byte((byte)v);
        }

        private void String(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            Count(bytes.Length);
            _out.Write(bytes);
        }
    }

    /// <summary>Reads the binary form; every problem throws <see cref="InvalidDataException"/>, which TryDecode turns into false.</summary>
    private sealed class Reader(byte[] data)
    {
        private int _at;

        public bool AtEnd => _at == data.Length;

        public byte Byte() => _at < data.Length ? data[_at++] : throw Invalid();

        public ImmutableArray<Block> Blocks(int depth) => Many(() => Block(depth));

        private Block Block(int depth)
        {
            CheckDepth(depth);
            return Byte() switch
            {
                ParagraphTag => new Paragraph(Inlines(depth + 1)),
                HeadingTag => Byte() is >= 1 and <= 4 and var level ? new Heading(level, Inlines(depth + 1)) : throw Invalid(),
                ListTag => List(depth),
                BlockquoteTag => new Blockquote(Blocks(depth + 1)),
                PreformattedTag => new Preformatted(String()),
                _ => throw Invalid(),
            };
        }

        private ListBlock List(int depth)
        {
            var ordered = Byte() switch
            {
                0 => false,
                1 => true,
                _ => throw Invalid(),
            };
            return new(ordered, Many(() => new ListItem(Blocks(depth + 1))));
        }

        private ImmutableArray<Inline> Inlines(int depth) => Many(() => Inline(depth));

        private Inline Inline(int depth)
        {
            CheckDepth(depth);
            return Byte() switch
            {
                TextTag => new Text(String()),
                BoldTag => new Bold(Inlines(depth + 1)),
                ItalicTag => new Italic(Inlines(depth + 1)),
                CodeTag => new Code(String()),
                LinkTag => new Link(Href(String()), Inlines(depth + 1)),
                LineBreakTag => new LineBreak(),
                _ => throw Invalid(),
            };
        }

        private static Uri Href(string text) =>
            Uri.TryCreate(text, UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
                ? url
                : throw Invalid();

        private static void CheckDepth(int depth)
        {
            if (depth > MaxDepth)
            {
                throw Invalid();
            }
        }

        private ImmutableArray<T> Many<T>(Func<T> read)
        {
            // Every item takes at least one byte, so a count past the remaining bytes is refused. Capacity is never
            // reserved from a claimed count: the list starts small and grows only with the items actually read.
            var count = Count();
            var items = ImmutableArray.CreateBuilder<T>(Math.Min(count, 64));
            for (var i = 0; i < count; i++)
            {
                items.Add(read());
            }

            return items.ToImmutable();
        }

        /// <summary>An unsigned LEB128 count or length, refused when it is past the remaining bytes.</summary>
        private int Count()
        {
            var value = 0UL;
            for (var shift = 0; ; shift += 7)
            {
                var b = shift <= 28 ? Byte() : throw Invalid();
                value |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80)
                {
                    break;
                }
            }

            return value <= (ulong)(data.Length - _at) ? (int)value : throw Invalid();
        }

        private string String()
        {
            var length = Count();
            try
            {
                return _strictUtf8.GetString(data, _at, length);
            }
            catch (DecoderFallbackException)
            {
                throw Invalid();
            }
            finally
            {
                _at += length;
            }
        }

        private static InvalidDataException Invalid() => new("The stored description is malformed.");
    }
}
