using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using JobRadar.Extraction.Packs;

namespace JobRadar.Extraction.Titles;

/// <summary>Turns a posted title into the one to show. Location suffixes aren't stripped yet: that needs place tables.</summary>
public static partial class TitleCleaner
{
    private static readonly string[] _separators = [" - ", " \u2013 ", " | ", "("];

    public static string Clean(string title) => Clean(title, LanguagePack.English);

    /// <summary>
    /// Drops emoji and other symbols, bracketed gender tags, a trailing segment that starts with a workplace word and
    /// requisition codes, then collapses whitespace. Never returns empty: if nothing would be left, the trimmed
    /// original is returned.
    /// </summary>
    public static string Clean(string title, LanguagePack pack)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(pack);
        var s = DropWorkplaceSuffix(DropGenderTags(DropSymbols(title), pack), pack);
        try
        {
            s = Code().Replace(s, " ");
        }
        catch (RegexMatchTimeoutException)
        {
            // A title that slow to match keeps its codes rather than failing the run.
        }

        s = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s.Length > 0 ? s : title.Trim();
    }

    /// <summary>Drops every text element that starts with an other symbol (So), which takes whole emoji sequences.</summary>
    private static string DropSymbols(string s)
    {
        var kept = new StringBuilder(s.Length);
        var elements = StringInfo.GetTextElementEnumerator(s);
        while (elements.MoveNext())
        {
            var element = (string)elements.Current;
            if (!Rune.TryGetRuneAt(element, 0, out var rune) || Rune.GetUnicodeCategory(rune) != UnicodeCategory.OtherSymbol)
            {
                kept.Append(element);
            }
        }

        return kept.ToString();
    }

    /// <summary>Drops "(m/w/d)" or "[H/F]": brackets whose content, ignoring case and spaces, is a gender tag.</summary>
    private static string DropGenderTags(string s, LanguagePack pack)
    {
        for (var open = s.IndexOfAny(['(', '[']); open >= 0; open = s.IndexOfAny(['(', '['], open + 1))
        {
            var close = s.IndexOf(s[open] == '(' ? ')' : ']', open + 1);
            if (close > 0 && pack.GenderTags.Any(tag => Squeeze(tag).Equals(Squeeze(s[(open + 1)..close]), StringComparison.OrdinalIgnoreCase)))
            {
                s = string.Concat(s.AsSpan(0, open), " ", s.AsSpan(close + 1));
            }
        }

        return s;
    }

    /// <summary>
    /// Cuts at the first " - ", " | ", an en dash between spaces or "(" whose rest starts with a workplace word ("Engineer - Remote, US");
    /// after "(", only when that parenthesis ends the title.
    /// </summary>
    private static string DropWorkplaceSuffix(string s, LanguagePack pack) => s[..FindWorkplaceSuffix(s, pack).At];

    /// <summary>
    /// The trailing segment <see cref="Clean(string, LanguagePack)"/> cuts as a workplace suffix, without its separator
    /// ("Remote, US" in "Engineer - Remote, US"), or null when there is none.
    /// </summary>
    internal static string? WorkplaceSuffix(string title, LanguagePack pack)
    {
        var s = DropGenderTags(DropSymbols(title), pack);
        var (at, separatorLength) = FindWorkplaceSuffix(s, pack);
        return at < s.Length ? s[(at + separatorLength)..].Trim() : null;
    }

    /// <summary>Where the workplace suffix starts and its separator's length; At is the text's length when there is none.</summary>
    private static (int At, int SeparatorLength) FindWorkplaceSuffix(string s, LanguagePack pack)
    {
        var cut = (At: s.Length, SeparatorLength: 0);
        foreach (var separator in _separators)
        {
            for (var at = s.IndexOf(separator, StringComparison.Ordinal); at >= 0 && at < cut.At; at = s.IndexOf(separator, at + 1, StringComparison.Ordinal))
            {
                var rest = s[(at + separator.Length)..].Trim();
                var close = rest.IndexOf(')', StringComparison.Ordinal);
                if (LeadingWorkplaceWord(rest, pack) is not null && (separator != "(" || close < 0 || close == rest.Length - 1))
                {
                    cut = (at, separator.Length);
                }
            }
        }

        return cut;
    }

    /// <summary>The pack's workplace word that <paramref name="text"/> starts with as a whole word, or null.</summary>
    internal static string? LeadingWorkplaceWord(string text, LanguagePack pack) =>
        pack.WorkplaceWords.FirstOrDefault(w => text.StartsWith(w, StringComparison.OrdinalIgnoreCase) && (text.Length == w.Length || !char.IsLetterOrDigit(text[w.Length])));

    private static string Squeeze(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));

    /// <summary>A requisition code with at least four digits, in brackets or at the end after an optional separator.</summary>
    [GeneratedRegex(
        @"\s*(?:[(\[]\s*(?:\#|\bR-|\bREQ-|\bJR|\bJob\s*ID:?\s*)\d{4,}\s*[)\]]|(?:[-\u2013|:,]\s*)?(?:\#|\bR-|\bREQ-|\bJR|\bJob\s*ID:?\s*)\d{4,}\s*$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex Code();
}
