using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Text;

namespace JobRadar.Extraction.Titles;

/// <summary>How well a posting's title fits a wanted one.</summary>
public enum TitleFit
{
    None = 0,

    /// <summary>The same field with another role ("Revenue Operations Specialist" for "Revenue Operations Analyst"), or the reverse.</summary>
    Partial = 1,

    /// <summary>The wanted job, whatever the word order, level, plurals or common abbreviations.</summary>
    Strong = 2,
}

/// <summary>
/// The wanted title that fits best, as it was written, with its words the posting's title has, and what differs: the
/// wanted words it lacks, then its first role word when none of its role words is wanted. All empty when nothing fits.
/// </summary>
public sealed record TitleMatch(TitleFit Fit, string? Wanted, IReadOnlyList<string> Matched, IReadOnlyList<string> Differed)
{
    public static TitleMatch None { get; } = new(TitleFit.None, null, [], []);
}

/// <summary>
/// Compares posting titles with a list of wanted ones, compiled once. Both sides are prepared the same way, down to a
/// set of words and the role words: the ones that can name the job, one for each part of the title. "Barista / Cashier"
/// has two, and in "Analyst, Revenue Operations" it's "analyst" that counts.
/// </summary>
public sealed partial class TitleMatcher
{
    private static readonly HashSet<string> _fillers = new(["of", "the", "and", "for", "to", "a", "an", "in", "at", "with"], StringComparer.Ordinal);

    // What follows one of these says where or for whom the job is, not what it is: "Director of Marketing".
    private static readonly HashSet<string> _roleEnds = new(["of", "to", "for", "in", "at", "with"], StringComparer.Ordinal);

    private readonly LanguagePack _pack;
    private readonly List<(string Text, PreparedTitle Title)> _wanted;

    public TitleMatcher(IReadOnlyList<string> wanted)
        : this(wanted, LanguagePack.English)
    {
    }

    /// <summary>Compiles the wanted titles. One without any words, such as "-", never matches.</summary>
    public TitleMatcher(IReadOnlyList<string> wanted, LanguagePack pack)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(pack);
        _pack = pack;
        _wanted = [.. wanted.Select(text => (text, Prepare(text, pack)))];
    }

    /// <summary>
    /// Strong when the title has every wanted word and one of its role words is wanted. Partial when none of its role
    /// words is, or when it has every wanted word except the one naming the wanted job; both need at least two matching
    /// words, so one shared word never counts. Words after a "to" that names whom the job is for only count for a strong
    /// match: "Assistant to the Marketing Director" isn't a marketing director's job. The best fit wins, then the first
    /// in the list.
    /// </summary>
    public TitleMatch Match(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        var posting = Prepare(title, _pack);
        var best = TitleMatch.None;
        foreach (var (text, wanted) in _wanted)
        {
            var fit = Compare(wanted, posting);
            if (fit > best.Fit)
            {
                best = new(
                    fit, text,
                    [.. wanted.Words.Where(w => posting.Words.ContainsKey(w.Key)).Select(w => w.Value)],
                    [.. wanted.Words.Where(w => !posting.Words.ContainsKey(w.Key)).Select(w => w.Value),
                     .. posting.Roles.Any(wanted.Words.ContainsKey) ? [] : posting.Roles.Take(1).Select(role => posting.Words[role])]);
            }
        }

        return best;
    }

    /// <summary>How well the title fits each wanted one, in their order.</summary>
    public IReadOnlyList<TitleFit> FitEach(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        var posting = Prepare(title, _pack);
        return _wanted.ConvertAll(wanted => Compare(wanted.Title, posting));
    }

    /// <summary>
    /// Every word of a title as titles are compared: folded, without a plural "s", split at slashes and hyphens, and with
    /// abbreviations spelled out. Levels and small words stay.
    /// </summary>
    public static IReadOnlyList<string> Words(string title) =>
        [.. Split(title).SelectMany(part => part).SelectMany(word => Expand(word, LanguagePack.English)).Select(word => word.Key)];

    private static TitleFit Compare(PreparedTitle wanted, PreparedTitle posting)
    {
        if (wanted.Roles.Count == 0 || posting.Roles.Count == 0)
        {
            return TitleFit.None;
        }

        if (wanted.Words.Keys.All(posting.Words.ContainsKey))
        {
            return posting.Roles.Any(wanted.Words.ContainsKey) ? TitleFit.Strong
                : wanted.Own.Count >= 2 && wanted.Words.Keys.All(posting.Own.Contains) ? TitleFit.Partial : TitleFit.None;
        }

        var others = wanted.Words.Keys.Where(w => w != wanted.Roles[0]).ToList();
        return others.Count(wanted.Own.Contains) >= 2 && others.TrueForAll(posting.Own.Contains) ? TitleFit.Partial : TitleFit.None;
    }

    private static PreparedTitle Prepare(string title, LanguagePack pack)
    {
        var parts = Split(TitleCleaner.Clean(title, pack));
        var intern = HasInternLevel(parts, pack);
        var kept = parts.ConvertAll(part => WithoutLevels(part, intern, pack));

        // A title that's only a level, such as "Lead", keeps it.
        if (!kept.Exists(part => part.Exists(w => w.NamesSomething)))
        {
            kept = parts;
        }

        // Levels go first, so "mid-level" is one but the "mid" of "mid-market" isn't.
        kept = kept.ConvertAll(part => part.SelectMany(word => Expand(word, pack)).ToList());
        var words = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var word in kept.SelectMany(part => part).Where(w => !_fillers.Contains(w.Folded)))
        {
            words.TryAdd(word.Key, word.Folded);
        }

        return new(words, kept.SelectMany(Own).Select(w => w.Key).ToHashSet(StringComparer.Ordinal), [.. kept.Select(Role).OfType<string>()]);
    }

    /// <summary>A part up to a "to" that follows a word naming a job; what comes after says whom the job is for.</summary>
    private static IEnumerable<Word> Own(List<Word> part)
    {
        var naming = part.FindIndex(w => w.NamesSomething);
        return part.TakeWhile((word, i) => word is not { Folded: "to", EndsRole: true } || naming < 0 || i < naming);
    }

    /// <summary>The title's words in its parts, split at commas, brackets, slashes, bars, colons and spaced dashes.</summary>
    private static List<List<Word>> Split(string title) => Split(Normalizer.Normalize(title));

    private static List<List<Word>> Split(NormText text)
    {
        List<List<Word>> parts = [[]];
        foreach (var token in Tokenizer.Tokenize(text))
        {
            var s = text.Text.Substring(token.Start, token.Length);
            if (token.Kind == TokenKind.Symbol)
            {
                if (TitleWords.EndsPart(text, token))
                {
                    parts.Add([]);
                }

                continue;
            }

            // The tokenizer keeps "rn/lpn" whole.
            var pieces = s.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var start = token.Start;
            for (var i = 0; i < pieces.Length; i++)
            {
                if (i > 0)
                {
                    parts.Add([]);
                }

                var folded = Normalizer.FoldKey(pieces[i]);
                parts[^1].Add(new(folded, _roleEnds.Contains(folded), start, pieces[i].Length));
                start += pieces[i].Length + 1;
            }
        }

        return parts;
    }

    /// <summary>
    /// The words an abbreviation stands for, also when it's written with a hyphen ("Rev-Ops"), or else a word split at its
    /// hyphens. None of them ends the role: the "to" of "GTM" or "go-to-market" is part of a name.
    /// </summary>
    private static IEnumerable<Word> Expand(Word word, LanguagePack pack)
    {
        if (pack.Expansions.TryGetValue(word.Folded.Replace("-", "", StringComparison.Ordinal), out var expansion))
        {
            return expansion.Select(w => new Word(w, EndsRole: false));
        }

        var pieces = word.Folded.Split('-', StringSplitOptions.RemoveEmptyEntries);
        return pieces.Length < 2
            ? [word]
            : pieces.SelectMany(piece => pack.Expansions.TryGetValue(piece, out var words) ? words : [piece]).Select(w => new Word(w, EndsRole: false));
    }

    /// <summary>
    /// A part without the words for levels that only modify a job, and without a ladder at its end ("Analyst II"). In an
    /// intern's title, a field left at the end becomes the job, whichever part says it's an intern's: "Software Engineering
    /// Intern" and "Intern - Software Engineering" are both a software engineer.
    /// </summary>
    private static List<Word> WithoutLevels(List<Word> part, bool intern, LanguagePack pack)
    {
        var words = part.ConvertAll(w => w.Key);
        var levels = TitleWords.MatchAliases(words, pack).Where(m => pack.LevelModifiers.Contains(m.Alias.Level));
        var drop = levels.SelectMany(m => Enumerable.Range(m.Start, m.Length)).ToHashSet();
        var kept = part.Where((_, i) => !drop.Contains(i)).ToList();
        if (kept.Count > 0 && pack.Ladders.ContainsKey(kept[^1].Key))
        {
            kept.RemoveAt(kept.Count - 1);
        }

        var last = kept.FindLastIndex(w => !w.Folded.All(char.IsAsciiDigit));
        if (last >= 0 && intern && pack.InternFields.TryGetValue(kept[last].Key, out var job))
        {
            kept[last] = new(job, EndsRole: false);
        }

        return kept;
    }

    /// <summary>
    /// The word that names the job in a part: the last one before any "of", "to", "for", "in", "at" or "with", leaving out
    /// numbers and filler words, or null when it has none. In "VP Sales" that's "president", not "sales".
    /// </summary>
    private static string? Role(List<Word> part)
    {
        if (part is [{ Key: "vice" }, { Key: "president" }, ..])
        {
            return "president";
        }

        var naming = part.FindIndex(w => w.NamesSomething);
        return naming < 0 ? null : part.Skip(naming).TakeWhile(w => !w.EndsRole).Last(w => w.NamesSomething).Key;
    }

    /// <summary>
    /// A title's words as compared, each with how it reads, those of them about this job rather than someone else's, and
    /// the word that names the job in each part that has one.
    /// </summary>
    private sealed record PreparedTitle(OrderedDictionary<string, string> Words, IReadOnlySet<string> Own, IReadOnlyList<string> Roles);

    /// <summary>A folded word, whether the job's name ends before it, and where it is in the title, with no length when it isn't there.</summary>
    private readonly record struct Word(string Folded, bool EndsRole, int Start = 0, int Length = 0)
    {
        public string Key => LanguagePack.Singular(Folded);

        public bool NamesSomething => !_fillers.Contains(Folded) && !Folded.All(c => char.IsAsciiDigit(c) || char.IsPunctuation(c));
    }
}
