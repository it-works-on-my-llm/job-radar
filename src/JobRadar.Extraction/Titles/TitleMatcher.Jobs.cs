using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Text;

namespace JobRadar.Extraction.Titles;

/// <summary>
/// One part of a title as written. Job is the part without level words, a ladder at its end, and numbers and small words
/// around what's left; it's empty when nothing is left, or when only the word "intern" makes the part a job
/// ("Software Engineering Intern"). BeforeComma says whether a comma ends the part.
/// </summary>
public sealed record TitlePart(string Text, string Job, bool BeforeComma);

/// <summary>
/// A job's name as compared with the wanted titles: the same key for every spelling and word order, whether it has a word
/// that names a wanted job, and the most words it shares with one wanted title.
/// </summary>
public sealed record RelatedJob(string Key, bool SharesRole, int SharedWords);

public sealed partial class TitleMatcher
{
    /// <summary>The parts of a title that have words, without what <see cref="TitleCleaner"/> drops.</summary>
    public static IReadOnlyList<TitlePart> Parts(string title)
    {
        var pack = LanguagePack.English;
        var text = Normalizer.Normalize(TitleCleaner.Clean(title, pack));
        var parts = Split(text).FindAll(part => part.Count > 0);
        var intern = HasInternLevel(parts, pack);
        return [.. parts.Select((part, i) => new TitlePart(
            Written(text, part[0], part[^1]),
            Job(text, part, WithoutLevels(part, intern, pack)),
            i + 1 < parts.Count && text.Text[(part[^1].Start + part[^1].Length)..parts[i + 1][0].Start].Trim() == ","))];
    }

    /// <summary>Compares a job's name with the wanted titles. Words that say whom the job is for don't count.</summary>
    public RelatedJob Relate(string job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var title = Prepare(job, _pack);
        return new(
            string.Join(' ', title.Words.Keys.Order(StringComparer.Ordinal)),
            _wanted.Exists(wanted => wanted.Title.Roles.Any(title.Roles.Contains)),
            _wanted.Select(wanted => wanted.Title.Words.Keys.Count(title.Own.Contains)).DefaultIfEmpty().Max());
    }

    private static bool HasInternLevel(List<List<Word>> parts, LanguagePack pack) =>
        parts.Exists(part => TitleWords.OwnLevels(part.ConvertAll(w => w.Key), pack).Exists(m => m.Alias.Level == "intern"));

    // The words that are left, with whatever is written between two that were next to each other.
    private static string Job(NormText text, List<Word> part, List<Word> left)
    {
        var first = left.FindIndex(w => w.NamesSomething && w.Folded != "or");
        var last = left.FindLastIndex(w => w.NamesSomething && w.Folded != "or");
        if (first < 0 || left.Exists(w => w.Length == 0))
        {
            return "";
        }

        var runs = new List<(int From, int To)>();
        foreach (var at in left[first..(last + 1)].Select(word => part.IndexOf(word)))
        {
            if (runs.Count > 0 && runs[^1].To == at - 1)
            {
                runs[^1] = (runs[^1].From, at);
            }
            else
            {
                runs.Add((at, at));
            }
        }

        return string.Join(' ', runs.Select(run => Written(text, part[run.From], part[run.To])));
    }

    private static string Written(NormText text, Word first, Word last)
    {
        var end = last.Start + last.Length;
        return text.Original[text.Map[first.Start]..(end < text.Text.Length ? text.Map[end] : text.Original.Length)].Trim();
    }
}
