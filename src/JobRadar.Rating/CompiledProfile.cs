using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Titles;

namespace JobRadar.Rating;

/// <summary>A posting's level and how many steps it is outside the wanted range: 0 inside, positive above, negative below.</summary>
public sealed record LevelEvidence(string Level, int StepsOutside);

/// <summary>
/// How a posting compares with a profile. A member is null when its profile field isn't set or the posting doesn't say:
/// the wanted title that fits best, the phrase to avoid its title has, its level, and whether its work mode is "wanted",
/// "other" or "unknown". ElsewhereIn holds the locations of an on-site or hybrid posting in none of the wanted places,
/// without those that name only a country or no place, such as "Multiple locations".
/// </summary>
public sealed record ProfileComparison(TitleMatch? Title, string? Avoided, LevelEvidence? Level, string? WorkMode, IReadOnlyList<string>? ElsewhereIn);

/// <summary>A validated profile compiled for scoring.</summary>
public sealed class CompiledProfile
{
    private readonly TitleMatcher? _titles;
    private readonly List<(string Text, IReadOnlyList<string> Words)> _avoid;
    private readonly (int From, int To)? _levels;
    private readonly HashSet<string> _workModes;
    private readonly List<Place> _places;

    internal CompiledProfile(ProfileDocument document)
    {
        var titles = Texts(document.Titles);
        _titles = titles.Count > 0 ? new(titles) : null;
        _avoid = Texts(document.AvoidTitles).ConvertAll(text => (text, TitleMatcher.Words(text)));
        _levels = document.Levels is { } range && (range.From ?? range.To) is not null
            ? (range.From is { } from ? Profile.Step(from) : 0, range.To is { } to ? Profile.Step(to) : Profile.Levels.Count - 1)
            : null;
        _workModes = Texts(document.WorkModes).ToHashSet(StringComparer.Ordinal);
        _places = Texts(document.Places).ConvertAll(Place.Wanted);
        if (document.Pay is { Minimum: { } minimum, Currency: { } currency } pay)
        {
            Pay = ((double)minimum * (Scorer.PerYear(pay.Period) ?? 1), currency);
        }
    }

    /// <summary>A profile with nothing set: no rule that uses it excludes a posting or takes points from it.</summary>
    public static CompiledProfile Empty { get; } = new(new ProfileDocument(1));

    /// <summary>The least pay wanted, as a yearly amount and its currency.</summary>
    public (double Annual, string Currency)? Pay { get; }

    public bool HasTitles => _titles is not null;

    public bool HasLevels => _levels is not null;

    public bool HasWorkModes => _workModes.Count > 0;

    /// <summary>Compiles a profile, throwing <see cref="InvalidDataException"/> if <see cref="Profile.Validate"/> reports anything.</summary>
    public static CompiledProfile Compile(ProfileDocument document)
    {
        var errors = Profile.Validate(document);
        return errors.Count == 0 ? new(document) : throw new InvalidDataException($"The profile isn't valid: {string.Join(" ", errors)}");
    }

    /// <summary>Compares a posting with every field that's set.</summary>
    public ProfileComparison Compare(ScoringInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var title = TitleMatcher.Words(input.Title);
        return new(
            title.Count > 0 ? _titles?.Match(input.Title) : null,
            _avoid.Find(phrase => Contains(title, phrase.Words)).Text,
            Level(input.Title),
            !HasWorkModes ? null : input.Workplace is null or "unknown" ? "unknown" : _workModes.Contains(input.Workplace) ? "wanted" : "other",
            _places.Count > 0 && input.Workplace is "onsite" or "hybrid" ? Elsewhere(input.Locations) : null);
    }

    /// <summary>Whether a title has a phrase to avoid, or a known level below the range or more than one step above it.</summary>
    internal bool LeavesOut(string title)
    {
        var words = TitleMatcher.Words(title);
        return _avoid.Exists(phrase => Contains(words, phrase.Words)) || Level(title) is { StepsOutside: < 0 or > 1 };
    }

    // The locations, when at least one names a place and none fits.
    private List<string>? Elsewhere(IReadOnlyList<string> locations)
    {
        var read = locations.Select(text => (Text: text, Place: Place.Location(text))).ToList();
        var named = read.Where(location => location.Place.NamesAPlace).Select(location => location.Text).ToList();
        return named.Count == 0 || read.Exists(location => _places.Exists(location.Place.Fits)) ? null : named;
    }

    // A level read with low confidence, such as a manager's, counts as unknown.
    private LevelEvidence? Level(string title)
    {
        if (_levels is not var (from, to) || Seniority.Detect(TitleCleaner.Clean(title)) is not { Confidence: not Confidence.Low } match)
        {
            return null;
        }

        int? step = match.Level switch
        {
            "intern" => 0,
            "junior" => 1,
            "mid" => 2,
            "senior" => 3,
            "staff" or "lead" => 4,
            "principal" or "head" or "director" => 5,
            "vp" => 6,
            "clevel" => 7,
            _ => null,
        };
        return step is { } at ? new(match.Level, at > to ? at - to : at < from ? at - from : 0) : null;
    }

    private static bool Contains(IReadOnlyList<string> words, IReadOnlyList<string> phrase) =>
        Enumerable.Range(0, Math.Max(0, words.Count - phrase.Count + 1)).Any(at => words.Skip(at).Take(phrase.Count).SequenceEqual(phrase));

    private static List<string> Texts(IReadOnlyList<string?>? texts) => [.. (texts ?? []).OfType<string>()];
}
