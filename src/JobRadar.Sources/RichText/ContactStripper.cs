using System.Buffers;
using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace JobRadar.Sources.RichText;

/// <summary>
/// Replaces email addresses and phone numbers in a document's text, code and preformatted strings (link text
/// included, link targets unchanged). A phone needs a strong signal, so salaries, dates and IDs stay.
/// </summary>
public static partial class ContactStripper
{
    public const string EmailRemoved = "[email removed]";
    public const string PhoneRemoved = "[phone removed]";
    public const string TextRemoved = "[text removed]";

    private const int CueWindowChars = 24;
    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private const int TimeoutMs = 100;

    private static readonly SearchValues<char> _triggers = SearchValues.Create("@0123456789");

    /// <summary>The stripped document, how many contacts were replaced, and whether a match timed out.</summary>
    public static (RichDocument Document, int ContactsRemoved, bool TimedOut) Strip(RichDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var pass = new Pass();
        var blocks = pass.Blocks(document.Blocks);
        return (new(blocks), pass.Removed, pass.TimedOut);
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+-]{1,64}@(?:[A-Za-z0-9-]{1,63}\.){1,8}[A-Za-z]{2,24}", Options, TimeoutMs)]
    private static partial Regex Email();

    // Digit groups joined by single separators, an optional +country code and (area code), not inside a word.
    [GeneratedRegex(@"(?<![\p{L}\p{N}_])(?<lead>\+[0-9]{1,3}[ .-]?)?(?<area>\([0-9]{1,5}\)[ .-]?)?[0-9]{1,15}(?:[ .-][0-9]{1,15}){0,7}(?![\p{L}\p{N}_])", Options, TimeoutMs)]
    private static partial Regex PhoneCandidate();

    [GeneratedRegex(@"^[0-9]{3}([ .-])[0-9]{3}\1[0-9]{4}$", Options, TimeoutMs)]
    private static partial Regex ThreeThreeFour();

    [GeneratedRegex(@"(?<![0-9])(?:[0-9]{4}[-./][0-9]{1,2}[-./][0-9]{1,2}|[0-9]{1,2}[-./][0-9]{1,2}[-./][0-9]{4})(?![0-9])", Options, TimeoutMs)]
    private static partial Regex DateShape();

    [GeneratedRegex(@"(?<!\p{L})(?:phone|telephone|tel|call|mobile|cell|whatsapp|text us|fax|telefon|téléphone|tél)(?!\p{L})", Options | RegexOptions.IgnoreCase, TimeoutMs)]
    private static partial Regex Cue();

    private static bool IsPhone(Match candidate, List<int> cueEnds)
    {
        var digits = candidate.Value.Count(char.IsAsciiDigit);
        if (digits is < 7 or > 15 || DateShape().IsMatch(candidate.Value))
        {
            return false;
        }

        return candidate.Groups["lead"].Success
            || candidate.Groups["area"].Success
            || ThreeThreeFour().IsMatch(candidate.Value)
            || cueEnds.Exists(end => end <= candidate.Index && candidate.Index - end <= CueWindowChars);
    }

    private sealed class Pass
    {
        public int Removed { get; private set; }

        public bool TimedOut { get; private set; }

        public ImmutableArray<Block> Blocks(ImmutableArray<Block> blocks) => [.. blocks.Select(Block)];

        private Block Block(Block block) => block switch
        {
            Paragraph p => new Paragraph(Inlines(p.Inlines)),
            Heading h => new Heading(h.Level, Inlines(h.Inlines)),
            ListBlock l => new ListBlock(l.Ordered, [.. l.Items.Select(item => new ListItem(Blocks(item.Blocks)))]),
            Blockquote q => new Blockquote(Blocks(q.Blocks)),
            Preformatted pre => new Preformatted(Scrub(pre.Text)),
            _ => block,
        };

        private ImmutableArray<Inline> Inlines(ImmutableArray<Inline> inlines) => [.. inlines.Select(Inline)];

        private Inline Inline(Inline inline) => inline switch
        {
            Text t => new Text(Scrub(t.Value)),
            Bold b => new Bold(Inlines(b.Inlines)),
            Italic i => new Italic(Inlines(i.Inlines)),
            Code c => new Code(Scrub(c.Text)),
            Link a => new Link(a.Href, Inlines(a.Inlines)),
            _ => inline,
        };

        /// <summary>Emails first, then phones. A timeout fails closed: the whole string is replaced.</summary>
        private string Scrub(string text)
        {
            if (!text.AsSpan().ContainsAny(_triggers))
            {
                return text;
            }

            var removed = 0;
            try
            {
                var withoutEmails = Email().Replace(text, _ =>
                {
                    removed++;
                    return EmailRemoved;
                });
                var cueEnds = Cue().Matches(withoutEmails).Select(m => m.Index + m.Length).ToList();
                var result = PhoneCandidate().Replace(withoutEmails, m =>
                {
                    if (!IsPhone(m, cueEnds))
                    {
                        return m.Value;
                    }

                    removed++;
                    return PhoneRemoved;
                });
                Removed += removed;
                return result;
            }
            catch (RegexMatchTimeoutException)
            {
                TimedOut = true;
                return TextRemoved;
            }
        }
    }
}
