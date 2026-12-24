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
    /// inside a phrase that isn't a level don't count: "Staff Nurse" has none, and "Senior Staff Nurse" is senior.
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
        var matches = MatchAliases(words, pack);
        var ladder = words.Count > 0 && pack.Ladders.TryGetValue(words[^1], out var last) ? last : null;
        var best = matches.OrderBy(m => m.Alias.Confidence).ThenByDescending(m => pack.Priority(m.Alias.Level)).FirstOrDefault();
        var seniority = best is not null ? Found(best.Start, best.Length, best.Alias)
            : ladder is not null ? Found(words.Count - 1, 1, ladder) : null;
        return new(words, matches, ladder, seniority);

        SeniorityMatch Found(int start, int length, CompiledAlias alias)
        {
            var end = tokens[start + length - 1].Start + tokens[start + length - 1].Length;
            var to = end < text.Text.Length ? text.Map[end] : title.Length;
            return new(alias.Level, alias.Confidence, title[text.Map[tokens[start].Start]..to]);
        }
    }

    /// <summary>The level aliases in a title's folded words, longest first at each position, outside the pack's not-level phrases.</summary>
    internal static IReadOnlyList<AliasMatch> MatchAliases(IReadOnlyList<string> words, LanguagePack pack)
    {
        var inside = pack.InsideNotLevels(words);
        var matches = new List<AliasMatch>();
        for (var i = 0; i < words.Count;)
        {
            var at = i;
            var alias = pack.Aliases.FirstOrDefault(a => a.Tokens.Count <= words.Count - at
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
