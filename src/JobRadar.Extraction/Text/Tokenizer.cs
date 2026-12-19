using System.Text;

namespace JobRadar.Extraction.Text;

public enum TokenKind
{
    Word,
    Number,
    Symbol,
}

/// <summary>A span of <see cref="NormText.Text"/>.</summary>
public readonly record struct Token(int Start, int Length, TokenKind Kind);

/// <summary>Splits a matching copy into words, numbers and symbols, keeping tech names such as c#, c++, .net and node.js whole.</summary>
public static class Tokenizer
{
    /// <summary>
    /// Words are runs of letters and digits, where '.', '-', '/' and '+' join the next run only once the word
    /// already has a letter (x86-64 and node.js stay whole, but 3-5 and 24/7 split); a leading '.' before a
    /// letter stays, and so does a trailing '#' or '++' after a letter. A token starting with a digit that
    /// is only digit groups separated by ',', '.', '\'' or a grouping space is a number. Anything else that
    /// isn't whitespace is a symbol of one character (one code point).
    /// </summary>
    public static IReadOnlyList<Token> Tokenize(NormText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var s = text.Text;
        var tokens = new List<Token>();
        var i = 0;
        while (i < s.Length)
        {
            if (char.IsWhiteSpace(s[i]))
            {
                i++;
                continue;
            }

            var word = WordEnd(s, i);
            if (word > i)
            {
                var number = char.IsAsciiDigit(s[i]) ? NumberEnd(text, i) : i;
                tokens.Add(number >= word ? new(i, number - i, TokenKind.Number) : new(i, word - i, TokenKind.Word));
                i = Math.Max(number, word);
                continue;
            }

            var length = Rune.TryGetRuneAt(s, i, out var rune) ? rune.Utf16SequenceLength : 1;
            tokens.Add(new(i, length, TokenKind.Symbol));
            i += length;
        }

        return tokens;
    }

    /// <summary>The end of the word starting at <paramref name="i"/>, or <paramref name="i"/> if none starts there.</summary>
    private static int WordEnd(string s, int i)
    {
        var start = i;
        if (s[i] == '.' && i + 1 < s.Length && char.IsLetter(s[i + 1]))
        {
            i++;
        }

        var end = RunEnd(s, i);
        if (end == i)
        {
            return start;
        }

        var letter = HasLetter(s, i, end);
        while (letter && end + 1 < s.Length && s[end] is '.' or '-' or '/' or '+' && IsWordChar(s, end + 1))
        {
            end = RunEnd(s, end + 1);
        }

        if (char.IsLetter(s[end - 1]))
        {
            if (end < s.Length && s[end] == '#' && (end + 1 == s.Length || !IsWordChar(s, end + 1)))
            {
                end++;
            }
            else if (end + 1 < s.Length && s[end] == '+' && s[end + 1] == '+')
            {
                end += 2;
            }
        }

        return end;
    }

    /// <summary>The end of the digit groups starting at <paramref name="i"/>.</summary>
    private static int NumberEnd(NormText text, int i)
    {
        var s = text.Text;
        var end = DigitsEnd(s, i);
        while (end + 1 < s.Length && (s[end] is ',' or '.' or '\'' || text.GroupSpaces.Contains(end)) && char.IsAsciiDigit(s[end + 1]))
        {
            end = DigitsEnd(s, end + 1);
        }

        return end;
    }

    private static int DigitsEnd(string s, int i)
    {
        while (i < s.Length && char.IsAsciiDigit(s[i]))
        {
            i++;
        }

        return i;
    }

    private static bool HasLetter(string s, int from, int to)
    {
        for (var i = from; i < to; i += char.IsSurrogatePair(s, i) ? 2 : 1)
        {
            if (Rune.TryGetRuneAt(s, i, out var rune) && Rune.IsLetter(rune))
            {
                return true;
            }
        }

        return false;
    }

    private static int RunEnd(string s, int i)
    {
        while (i < s.Length && IsWordChar(s, i))
        {
            i += char.IsSurrogatePair(s, i) ? 2 : 1;
        }

        return i;
    }

    /// <summary>Letters, digits and the marks that combine with them, by code point.</summary>
    private static bool IsWordChar(string s, int i) =>
        Rune.TryGetRuneAt(s, i, out var rune) && (Rune.IsLetterOrDigit(rune) || Rune.GetUnicodeCategory(rune) is
            System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark);
}
