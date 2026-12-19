using System.Globalization;
using System.Text;

namespace JobRadar.Extraction.Text;

/// <summary>
/// The matching copy of a text. <see cref="Map"/> gives, for every index in <see cref="Text"/>, the index in
/// the original where the text element it came from starts: a character from a ligature, a decomposed
/// letter or an emoji sequence points at the start of that whole element. <see cref="GroupSpaces"/> holds the
/// indices of spaces that were thin, narrow no-break or figure spaces, which can group digits.
/// </summary>
public sealed record NormText(string Original, string Text, IReadOnlyList<int> Map, IReadOnlySet<int> GroupSpaces);

/// <summary>The normalization extraction and rating share, so both match the same text the same way.</summary>
public static class Normalizer
{
    /// <summary>
    /// Builds the matching copy. Each text element of <paramref name="text"/> is transformed on its own:
    /// soft hyphens, zero-width characters and BOMs are removed; special spaces become ' '; dashes other
    /// than the en dash become '-', and curly quotes straight ones; then NFKC, invariant lowercase
    /// (with the dotted capital İ, which invariant lowercase leaves unchanged, made 'i'), and ß to ss.
    /// </summary>
    public static NormText Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var output = new StringBuilder(text.Length);
        var map = new List<int>(text.Length);
        var groupSpaces = new HashSet<int>();
        var element = new StringBuilder();
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var start = elements.ElementIndex;
            var grouping = false;
            element.Clear();
            foreach (var c in (string)elements.Current)
            {
                if (Replace(c) is { } replaced)
                {
                    element.Append(replaced);
                    grouping |= c is '\u2009' or '\u202F' or '\u2007';
                }
            }

            var transformed = Lower(Valid(element.ToString()).Normalize(NormalizationForm.FormKC));
            foreach (var c in transformed)
            {
                if (grouping && c == ' ')
                {
                    groupSpaces.Add(output.Length);
                }

                output.Append(c);
                map.Add(start);
            }
        }

        return new(text, output.ToString(), map, groupSpaces);
    }

    /// <summary>
    /// For keys only: strips accents from normalized text (NFD, nonspacing marks dropped, NFC) and folds the
    /// letters that have no decomposition: ø, æ, œ, ł, đ, þ and the dotless ı.
    /// </summary>
    public static string FoldKey(string normalized)
    {
        ArgumentNullException.ThrowIfNull(normalized);
        var folded = new StringBuilder(normalized.Length);
        foreach (var c in Valid(normalized).Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            folded.Append(c switch
            {
                'ø' => "o",
                'æ' => "ae",
                'œ' => "oe",
                'ł' => "l",
                'đ' => "d",
                'þ' => "th",
                '\u0131' => "i",
                _ => c.ToString(),
            });
        }

        return folded.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>The per-character step before NFKC, or null to remove the character.</summary>
    private static char? Replace(char c) => c switch
    {
        '\u00AD' or '\u200B' or '\u200C' or '\u200D' or '\uFEFF' => null,
        '\u2010' or '\u2011' or '\u2012' or '\u2014' or '\u2015' or '\u2212' or '\uFE58' or '\uFE63' or '\uFF0D' => '-',
        '\u2018' or '\u2019' or '\u201A' or '\u201B' => '\'',
        '\u201C' or '\u201D' or '\u201E' or '\u201F' => '"',
        _ when CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator => ' ',
        _ => c,
    };

    private static string Lower(string s)
    {
        var lower = s.ToLowerInvariant().Replace('\u0130', 'i');
        return lower.Contains('ß', StringComparison.Ordinal) ? lower.Replace("ß", "ss", StringComparison.Ordinal) : lower;
    }

    /// <summary>Replaces unpaired surrogates, which normalization rejects, with U+FFFD.</summary>
    private static string Valid(string s)
    {
        var chars = s.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (char.IsHighSurrogate(chars[i]) && i + 1 < chars.Length && char.IsLowSurrogate(chars[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(chars[i]))
            {
                chars[i] = '\uFFFD';
            }
        }

        return new string(chars);
    }
}
