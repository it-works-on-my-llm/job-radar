using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Text;

namespace JobRadar.Extraction.Titles;

/// <summary>A title's seniority: the level, how sure the match is, and the words of the title that matched.</summary>
public sealed record SeniorityMatch(string Level, Confidence Confidence, string Words);

public static class Seniority
{
    public static SeniorityMatch? Detect(string cleanedTitle) => Detect(cleanedTitle, LanguagePack.English);

    /// <summary>
    /// Matches the pack's aliases as whole token sequences over the folded words, longest first at each position.
    /// The most confident match wins (high over medium over low), and the higher-priority level breaks ties, so
    /// "Senior Product Manager" is senior; a ladder ("Engineer II") counts only when no alias matched. Level words
    /// inside a phrase that isn't a level don't count: "Staff Nurse" has none, and "Senior Staff Nurse" is senior. Nor do
    /// someone else's: "Assistant to the CEO" has none. An intern's title that names another level is still an intern's:
    /// "Marketing Director Intern".
    /// </summary>
    public static SeniorityMatch? Detect(string cleanedTitle, LanguagePack pack) => TitleWords.Read(cleanedTitle, pack).Seniority;
}

/// <summary>
/// <see cref="TitleKey"/> is the folded words of a cleaned title with each seniority alias made its level name, so
/// "Sr." and "Senior" agree. <see cref="FamilyKey"/> leaves out those words and a trailing ladder.
/// </summary>
public readonly record struct TitleKeys(string TitleKey, string FamilyKey)
{
    public static TitleKeys Derive(string cleanedTitle) => Derive(cleanedTitle, LanguagePack.English);

    public static TitleKeys Derive(string cleanedTitle, LanguagePack pack)
    {
        var read = TitleWords.Read(cleanedTitle, pack);
        var key = new List<string>();
        var family = new List<string>();
        for (var i = 0; i < read.Words.Count; i++)
        {
            if (read.Matches.FirstOrDefault(m => m.Start == i) is { } match)
            {
                key.Add(match.Alias.Level);
                i += match.Length - 1;
                continue;
            }

            key.Add(read.Words[i]);
            if (read.Ladder is null || i < read.Words.Count - 1)
            {
                family.Add(read.Words[i]);
            }
        }

        var titleKey = string.Join(' ', key);
        return new(titleKey, family.Count > 0 ? string.Join(' ', family) : titleKey);
    }
}

internal sealed record AliasMatch(int Start, int Length, CompiledAlias Alias);

internal sealed record TitleWords(IReadOnlyList<string> Words, IReadOnlyList<AliasMatch> Matches, CompiledAlias? Ladder, SeniorityMatch? Seniority)
{
    internal static TitleWords Read(string title, LanguagePack pack)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(pack);
        var text = Normalizer.Normalize(title);
        var tokens = Tokenizer.Tokenize(text).Where(t => t.Kind != TokenKind.Symbol).ToList();
        var words = tokens.ConvertAll(t => Normalizer.FoldKey(text.Text.Substring(t.Start, t.Length)));
        var starts = tokens.ConvertAll(_ => false);
        var ended = false;
        var next = 0;
        foreach (var token in Tokenizer.Tokenize(text))
        {
            if (token.Kind != TokenKind.Symbol)
            {
                starts[next++] = ended;
                ended = false;
            }

            ended |= EndsPart(text, token);
        }

        var matches = OwnLevels(MatchAliases(words, pack), words, starts, pack);
        var ladder = words.Count > 0 && pack.Ladders.TryGetValue(words[^1], out var last) ? last : null;
        var intern = matches.FirstOrDefault(m => m.Alias.Level == "intern" && NamesTheJob(m.Start + m.Length));
        var best = intern ?? matches.OrderBy(m => m.Alias.Confidence).ThenByDescending(m => pack.Priority(m.Alias.Level)).FirstOrDefault();
        var seniority = best is not null ? Found(best.Start, best.Length, best.Alias)
            : ladder is not null ? Found(words.Count - 1, 1, ladder) : null;
        return new(words, matches, ladder, seniority);

        // Whether the word before this one is what the job is: the last of its part, leaving out a year, or right before
        // where or for whom it is.
        bool NamesTheJob(int next)
        {
            while (next < words.Count && !starts[next] && tokens[next].Kind == TokenKind.Number)
            {
                next++;
            }

            return next == words.Count || starts[next] || words[next] is "to" or "for" or "of" or "in" or "at" or "with";
        }

        SeniorityMatch Found(int start, int length, CompiledAlias alias)
        {
            var end = tokens[start + length - 1].Start + tokens[start + length - 1].Length;
            var to = end < text.Text.Length ? text.Map[end] : title.Length;
            return new(alias.Level, alias.Confidence, title[text.Map[tokens[start].Start]..to]);
        }
    }

    /// <summary>
    /// Whether a part of the title ends at this token: a comma, bracket, slash, bar, colon or spaced dash. The tokenizer
    /// keeps "rn/lpn" whole, so a word with a slash ends one too.
    /// </summary>
    internal static bool EndsPart(NormText text, Token token)
    {
        var s = text.Text.AsSpan(token.Start, token.Length);
        return token.Kind != TokenKind.Symbol ? s.Contains('/')
            : s is "," or "(" or ")" or "[" or "]" or "{" or "}" or "/" or "|" or ":" || (s is "-" or "\u2013" && Spaced(text.Text, token.Start));
    }

    private static bool Spaced(string s, int at) => at > 0 && s[at - 1] == ' ' && at + 1 < s.Length && s[at + 1] == ' ';

    /// <summary>One part's levels, without someone else's.</summary>
    internal static List<AliasMatch> OwnLevels(List<string> part, LanguagePack pack) => OwnLevels(MatchAliases(part, pack), part, part.ConvertAll(_ => false), pack);

    /// <summary>
    /// Leaves out the levels of someone else: those after "to", "for" or "of", up to the end of that part of the title.
    /// They count when a level comes right before, as in "Mid to Senior Engineer" or "VP of Sales". The "of" of a phrase
    /// that isn't a level is part of the job's name, so "Chief of Staff Intern" is an intern.
    /// </summary>
    private static List<AliasMatch> OwnLevels(IReadOnlyList<AliasMatch> matches, List<string> words, List<bool> startsPart, LanguagePack pack)
    {
        var inside = pack.InsideNotLevels(words);
        var starting = matches.ToDictionary(m => m.Start);
        var own = new List<AliasMatch>();
        var others = false;
        for (var i = 0; i < words.Count; i++)
        {
            others &= !startsPart[i];
            if (starting.TryGetValue(i, out var match))
            {
                if (!others)
                {
                    own.Add(match);
                }

                i += match.Length - 1;
            }
            else if (words[i] is "to" or "for" or "of" && !inside[i])
            {
                others |= startsPart[i] || own.Count == 0 || own[^1].Start + own[^1].Length != i;
            }
        }

        return own;
    }

    /// <summary>The level aliases in a title's folded words, longest first at each position, outside the pack's not-level phrases.</summary>
    internal static IReadOnlyList<AliasMatch> MatchAliases(IReadOnlyList<string> words, LanguagePack pack)
    {
        var inside = pack.InsideNotLevels(words);
        var matches = new List<AliasMatch>();
        for (var i = 0; i < words.Count;)
        {
            var at = i;
            var alias = pack.Aliases.FirstOrDefault(a => a.Tokens[0] == words[at] && a.Tokens.Count <= words.Count - at
                && a.Tokens.Select((token, j) => !inside[at + j] && token == words[at + j]).All(same => same));
            if (alias is null)
            {
                i++;
                continue;
            }

            matches.Add(new(i, alias.Tokens.Count, alias));
            i += alias.Tokens.Count;
        }

        return matches;
    }
}
