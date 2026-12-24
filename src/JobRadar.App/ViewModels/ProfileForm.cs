using System.Globalization;
using System.Text.RegularExpressions;
using JobRadar.Rating;

namespace JobRadar.App.ViewModels;

/// <summary>
/// The Profile page's fields as typed: one entry per line. It turns into a profile and back, and puts a profile's
/// problems in words.
/// </summary>
public sealed partial record ProfileForm(string Titles, string AvoidTitles, string Places)
{
    // The page's fields, as a profile names them.
    private static readonly string[] _order = ["titles", "avoidTitles", "places"];

    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    /// <summary>A stored profile as the page shows it.</summary>
    public static ProfileForm From(ProfileDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new(Lines(document.Titles), Lines(document.AvoidTitles), Lines(document.Places));

        static string Lines(IReadOnlyList<string?>? texts) => string.Join(Environment.NewLine, texts ?? []);
    }

    /// <summary>
    /// The profile these fields describe, leaving out empty ones. It isn't checked: <see cref="Profile.Validate"/> does that.
    /// </summary>
    public ProfileDocument ToDocument()
    {
        return new(1, Texts(Titles), Texts(AvoidTitles), Places: Texts(Places));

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

    [GeneratedRegex("^/(?<field>[A-Za-z]+)(/(?<at>[A-Za-z0-9]+))?: (?<message>.*)$", RegexOptions.Singleline)]
    private static partial Regex Pointer();
}
