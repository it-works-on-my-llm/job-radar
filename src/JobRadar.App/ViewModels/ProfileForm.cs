using System.Globalization;
using System.Text.RegularExpressions;
using JobRadar.Rating;

namespace JobRadar.App.ViewModels;

/// <summary>
/// The Profile page's fields as typed: one entry per line, levels by their place in <see cref="LevelNames"/>, and pay
/// as text in the person's own culture. It turns into a profile and back, and puts a profile's problems in words.
/// </summary>
public sealed partial record ProfileForm(
    string Titles, string AvoidTitles, int LevelFrom, int LevelTo, bool Remote, bool Hybrid, bool OnSite, string Places,
    string PayAmount, string PayCurrency, int PayPeriod)
{
    /// <summary>"Any", then a name for each of <see cref="Profile.Levels"/>.</summary>
    public static readonly IReadOnlyList<string> LevelNames =
        ["Any", "Intern or trainee", "Entry level or junior", "Mid level", "Senior", "Lead or staff", "Principal, head or director", "Vice president", "Executive"];

    public static readonly IReadOnlyList<string> PeriodNames = ["per year", "per month", "per week", "per day", "per hour"];

    private static readonly string[] _periods = ["year", "month", "week", "day", "hour"];

    // The page's fields, as a profile names them.
    private static readonly string[] _order = ["titles", "avoidTitles", "levels", "workModes", "places", "pay"];

    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    /// <summary>A stored profile as the page shows it.</summary>
    public static ProfileForm From(ProfileDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var modes = document.WorkModes ?? [];
        return new(
            Lines(document.Titles), Lines(document.AvoidTitles), Level(document.Levels?.From), Level(document.Levels?.To),
            modes.Contains("remote"), modes.Contains("hybrid"), modes.Contains("onsite"), Lines(document.Places),
            document.Pay?.Minimum?.ToString("#,##0.############", Culture) ?? "", document.Pay?.Currency ?? OwnCurrency(),
            Math.Max(0, Array.IndexOf(_periods, document.Pay?.Period)));

        static string Lines(IReadOnlyList<string?>? texts) => string.Join(Environment.NewLine, texts ?? []);
        static int Level(string? name) => name is null ? 0 : Profile.Levels.ToList().IndexOf(name) + 1;
    }

    /// <summary>
    /// The profile these fields describe, leaving out empty ones. It isn't checked: a pay amount that isn't a number has
    /// no value, which <see cref="Profile.Validate"/> reports, while an empty one means that no pay is set.
    /// </summary>
    public ProfileDocument ToDocument()
    {
        List<string> modes = [.. Remote ? ["remote"] : Array.Empty<string>(), .. Hybrid ? ["hybrid"] : Array.Empty<string>(), .. OnSite ? ["onsite"] : Array.Empty<string>()];
        return new(
            1, Texts(Titles), Texts(AvoidTitles), LevelFrom <= 0 && LevelTo <= 0 ? null : new(Level(LevelFrom), Level(LevelTo)),
            modes.Count > 0 ? modes : null, Texts(Places),
            string.IsNullOrWhiteSpace(PayAmount) ? null : new(Amount(PayAmount), PayCurrency.Trim().ToUpperInvariant(), _periods[Math.Max(0, PayPeriod)]));

        static string? Level(int at) => at > 0 ? Profile.Levels[at - 1] : null;
        static List<string>? Texts(string typed) => Entries(typed) is { Count: > 0 } entries ? entries.ConvertAll(entry => entry.Text) : null;
    }

    /// <summary>
    /// The problems <see cref="Profile.Validate"/> found in <see cref="ToDocument"/>, with the field and line each is in
    /// instead of its place in the document, in the page's order.
    /// </summary>
    public IReadOnlyList<string> InWords(IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        return [.. errors.Select(error => (Match: Pointer().Match(error), Text: error))
            .OrderBy(error => Array.IndexOf(_order, error.Match.Groups["field"].Value)).Select(error => InWords(error.Match, error.Text))];
    }

    private string InWords(Match error, string text)
    {
        var (field, at, message) = (error.Groups["field"].Value, error.Groups["at"].Value, error.Groups["message"].Value);
        return field switch
        {
            "titles" => Listed("Job titles", Titles, Profile.MaxTitles, at, message),
            "avoidTitles" => Listed("Titles to avoid", AvoidTitles, Profile.MaxAvoidTitles, at, message),
            "places" => Listed("Places", Places, Profile.MaxPlaces, at, message),
            "levels" => "Level: \"From\" is above \"To\".",
            "pay" when at == "currency" => "Least pay: the currency must be three letters, such as USD.",
            "pay" => string.Create(Culture, $"Least pay: enter a number above 0, such as {60000:N0}, or leave it empty."),
            _ => error.Success ? message : text,
        };
    }

    private static string Listed(string name, string typed, int limit, string at, string message)
    {
        var entries = Entries(typed);
        return int.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < entries.Count
            ? string.Create(Culture, $"{name}, line {entries[index].Line}: {(message == "is blank." ? "has no words." : message)}")
            : string.Create(Culture, $"{name}: there are {entries.Count}, and the limit is {limit}.");
    }

    // The lines with something on them, each with its number as the box shows it, counted from 1.
    private static List<(string Text, int Line)> Entries(string typed) =>
        [.. typed.ReplaceLineEndings("\n").Split('\n').Select((text, i) => (text.Trim(), i + 1)).Where(entry => entry.Item1.Length > 0)];

    // A number in the person's culture, with its group separators all in place or none at all: a misplaced one is more
    // likely another culture's decimal separator, and reading "1,5" as 15 would be wrong.
    private static decimal? Amount(string typed)
    {
        var numbers = Culture.NumberFormat;
        var group = numbers.NumberGroupSeparator;
        var text = string.Concat(typed.Trim().Select(c =>
            char.IsWhiteSpace(c) && string.IsNullOrWhiteSpace(group) || c is '\'' or '\u2019' && group is "'" or "\u2019" ? group : c.ToString()));
        if (!decimal.TryParse(text, NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint, Culture, out var amount))
        {
            return null;
        }

        var whole = text.Split(numbers.NumberDecimalSeparator)[0];
        return !whole.Contains(group, StringComparison.Ordinal) || whole == decimal.Truncate(amount).ToString("N0", Culture) ? amount : null;
    }

    // The currency where the person is, as a starting point.
    private static string OwnCurrency()
    {
        try
        {
            return new RegionInfo(Culture.Name).ISOCurrencySymbol is { Length: 3 } code && code.All(char.IsAsciiLetterUpper) ? code : "USD";
        }
        catch (ArgumentException)
        {
            // The culture names no country.
            return "USD";
        }
    }

    [GeneratedRegex("^/(?<field>[A-Za-z]+)(/(?<at>[A-Za-z0-9]+))?: (?<message>.*)$", RegexOptions.Singleline)]
    private static partial Regex Pointer();
}
