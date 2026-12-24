using JobRadar.Data;
using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Titles;

namespace JobRadar.Rating;

/// <summary>How many postings fit a wanted title, and how many are only related to it.</summary>
public sealed record TitleCount(string Title, int Fits, int Related);

/// <summary>A job's name found in stored postings, and how many of them have it.</summary>
public sealed record TitleSuggestion(string Title, int Postings);

/// <summary>
/// How wanted titles do against stored postings: a count for each, in their order, and other names that jobs like them
/// go by.
/// </summary>
public sealed record TitleCheck(IReadOnlyList<TitleCount> Titles, IReadOnlyList<TitleSuggestion> Suggestions, int Postings)
{
    public const int MaxSuggestions = 8;

    // What a company's full name has after the name a title uses.
    private static readonly HashSet<string> _companyEndings = new(
        ["inc", "incorporated", "llc", "ltd", "limited", "corp", "corporation", "co", "company", "plc", "gmbh"], StringComparer.Ordinal);

    /// <summary>
    /// Checks the profile's titles as they are, valid or not. A suggestion comes from a posting that no wanted title fits,
    /// that has no title to avoid, and that isn't at a known level the range excludes; one step above is fine. It shares a
    /// word with a wanted title. Best first: those that share the word naming the job, then the most words, then the most
    /// postings, then by name. There are none once the profile has all the titles it can.
    /// </summary>
    public static TitleCheck Run(ProfileDocument profile, IReadOnlyList<PostingTitle> postings)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(postings);
        List<string> titles = [.. (profile.Titles ?? []).OfType<string>()];
        var matcher = new TitleMatcher(titles);
        var limits = Limits(profile);
        var counts = titles.ConvertAll(title => (Fits: 0, Related: 0));
        var jobs = new Dictionary<string, (RelatedJob Job, Dictionary<string, int> Spellings)>(StringComparer.Ordinal);
        foreach (var (fits, found) in postings.AsParallel().Select(posting => Read(posting, matcher, limits)))
        {
            for (var i = 0; i < fits.Count; i++)
            {
                counts[i] = (counts[i].Fits + (fits[i] == TitleFit.Strong ? 1 : 0), counts[i].Related + (fits[i] == TitleFit.Partial ? 1 : 0));
            }

            if (found is not var (name, job))
            {
                continue;
            }

            // One spelling can share more than another: in "Engineer, Backend" either word can name the job.
            var group = jobs.TryGetValue(job.Key, out var known)
                ? known with { Job = new(job.Key, known.Job.SharesRole || job.SharesRole, Math.Max(known.Job.SharedWords, job.SharedWords)) }
                : (Job: job, Spellings: new(StringComparer.Ordinal));
            jobs[job.Key] = group;
            group.Spellings[name] = group.Spellings.GetValueOrDefault(name) + 1;
        }

        var suggestions = jobs.Values
            .Select(group => (group.Job, Suggestion: new TitleSuggestion(
                group.Spellings.OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal).First().Key, group.Spellings.Values.Sum())))
            .Where(found => CanBeWanted(found.Suggestion.Title))
            .OrderByDescending(found => found.Job.SharesRole).ThenByDescending(found => found.Job.SharedWords).ThenByDescending(found => found.Suggestion.Postings)
            .ThenBy(found => found.Suggestion.Title, StringComparer.OrdinalIgnoreCase).ThenBy(found => found.Suggestion.Title, StringComparer.Ordinal)
            .Take(titles.Count < Profile.MaxTitles ? MaxSuggestions : 0).Select(found => found.Suggestion);
        return new([.. titles.Select((title, i) => new TitleCount(title, counts[i].Fits, counts[i].Related))], [.. suggestions], postings.Count);
    }

    // How a posting fits each title, and the job it suggests, if any.
    private static (IReadOnlyList<TitleFit> Fits, (string Name, RelatedJob Job)? Suggested) Read(PostingTitle posting, TitleMatcher wanted, CompiledProfile limits)
    {
        var fits = wanted.FitEach(posting.Title);
        return (fits, fits.Contains(TitleFit.Strong) || Job(posting, wanted) is not { } job || limits.LeavesOut(posting.Title) ? null : job);
    }

    // What's typed may have mistakes in it: a phrase without words is left out, and so is a range the wrong way round.
    private static CompiledProfile Limits(ProfileDocument profile)
    {
        var levels = new ProfileDocument(1, Levels: profile.Levels);
        return new(levels with
        {
            AvoidTitles = [.. (profile.AvoidTitles ?? []).OfType<string>().Where(phrase => TitleMatcher.Words(phrase).Count > 0)],
            Levels = Profile.Validate(levels).Count == 0 ? profile.Levels : null,
        });
    }

    private static bool CanBeWanted(string title) => Profile.Validate(new(1, [title])).Count == 0;

    /// <summary>
    /// The job a title names, if it shares a word with a wanted one: the first part that names a wanted kind of job, or
    /// else the first part. "Payments - Backend Engineer" is a backend engineer. Parts that are only a workplace, a place
    /// or the company don't count.
    /// </summary>
    private static (string Name, RelatedJob Job)? Job(PostingTitle posting, TitleMatcher wanted)
    {
        var parts = TitleMatcher.Parts(posting.Title);
        var locations = parts.Count > 1 ? IngestScorer.Locations(posting.Locations).Select(TitleMatcher.Words).ToList() : [];
        var company = TitleMatcher.Words(posting.Company ?? "");
        var named = parts.Select(part => part.Job.Length > 0 && !(parts.Count > 1 && IsElsewhere(part.Text, locations, company))).ToList();
        (string, RelatedJob)? first = null;
        for (var i = 0; i < parts.Count; i++)
        {
            if (!named[i])
            {
                continue;
            }

            // "Analyst, Revenue Operations" is one name; "Analyst" alone would be any analyst.
            var name = parts[i].BeforeComma && named[i + 1] && !parts[i].Job.Contains(' ', StringComparison.Ordinal) ? $"{parts[i].Job}, {parts[i + 1].Job}" : parts[i].Job;
            var job = wanted.Relate(name);
            if (job.SharesRole)
            {
                return (name, job);
            }

            first ??= (name, job);
        }

        return first is var (_, related) && related.SharedWords > 0 ? first : null;
    }

    private static bool IsElsewhere(string part, List<IReadOnlyList<string>> locations, IReadOnlyList<string> company)
    {
        var words = TitleMatcher.Words(part);
        return LanguagePack.English.WorkplaceWords.Contains(part, StringComparer.OrdinalIgnoreCase)
            || Place.Location(part).IsOnlyKnownNames
            || locations.Exists(location => words.All(location.Contains))
            || (company.Count >= words.Count && company.Take(words.Count).SequenceEqual(words) && company.Skip(words.Count).All(_companyEndings.Contains));
    }
}
