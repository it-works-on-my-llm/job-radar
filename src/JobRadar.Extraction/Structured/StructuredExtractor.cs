using JobRadar.Data;
using JobRadar.Extraction.Packs;
using JobRadar.Extraction.Titles;
using JobRadar.Sources;
using JobRadar.Sources.Transforms;

namespace JobRadar.Extraction.Structured;

/// <summary>
/// Turns a mapped posting's structured fields into typed values with provenance. It is pure and never throws on
/// posting content: a value it can't read is left out, and one it can't map stays unknown at low confidence.
/// </summary>
public static class StructuredExtractor
{
    private const int MaxLocations = 20;
    private static readonly string[] _locationSeparators = ["\r\n", "\r", ";", " | ", " / ", " or "];

    public static StructuredFields Extract(MappedPosting posting, SourceRow source) =>
        Extract(posting, source, LanguagePack.English, StructuredMapping.Default);

    public static StructuredFields Extract(MappedPosting posting, SourceRow source, LanguagePack pack, StructuredMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(posting);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentNullException.ThrowIfNull(mapping);
        var (department, departmentPath) = Text(posting.Fields, FieldTarget.Department);
        return new(
            Salary(posting.Fields, mapping),
            Workplace(posting, pack, mapping),
            Employment(posting.Fields, mapping),
            Locations(posting.Fields, pack),
            Company(posting.Fields, source),
            department is null ? null : new(department, Origin.StructuredAts, departmentPath, "structured.department", Confidence.High, Caveats.None),
            StructuredFields.ConfigVersionOf(pack, mapping));
    }

    /// <summary>
    /// Amounts below zero are dropped as implausible, one bound alone is a partial range, and min above max is kept
    /// as given but implausible. The currency is kept only as three ASCII letters; a missing period is inferred unknown.
    /// </summary>
    private static Extracted<Salary>? Salary(IReadOnlyDictionary<FieldTarget, MappedField> fields, StructuredMapping mapping)
    {
        var paths = new List<string>();
        var min = Amount(FieldTarget.SalaryMin);
        var max = Amount(FieldTarget.SalaryMax);
        if (min is null && max is null)
        {
            return null;
        }

        var flags = Caveats.None;
        if (min < 0 || max < 0)
        {
            flags |= Caveats.Implausible;
            (min, max) = (min < 0 ? null : min, max < 0 ? null : max);
        }

        flags |= (min is null) != (max is null) ? Caveats.PartialRange : min > max ? Caveats.Implausible : Caveats.None;
        var (currencyText, currencyPath) = Text(fields, FieldTarget.SalaryCurrency);
        var currency = currencyText?.Trim() is { Length: 3 } code && code.All(char.IsAsciiLetter) ? code.ToUpperInvariant() : null;
        var (periodText, periodPath) = Text(fields, FieldTarget.SalaryPeriod);
        var period = periodText is null ? null : mapping.MapSalaryPeriod(periodText);
        var confidence = periodText is null ? Confidence.Medium : period is null ? Confidence.Low : Confidence.High;
        flags |= periodText is null ? Caveats.Inferred : Caveats.None;
        paths.AddRange(new[] { currencyText is null ? null : currencyPath, periodText is null ? null : periodPath }.OfType<string>());
        return new(
            new(min, max, currency, period ?? SalaryPeriod.Unknown), Origin.StructuredAts, string.Join(", ", paths), "structured.salary",
            flags.HasFlag(Caveats.Implausible) ? Confidence.Low : confidence, flags);

        decimal? Amount(FieldTarget target)
        {
            if (!fields.TryGetValue(target, out var field) || field.Value is not NumberValue number)
            {
                return null;
            }

            paths.Add(field.Path);
            return number.Number;
        }
    }

    /// <summary>
    /// The board's mapped value wins, flagged as a conflict when the title or location names another mode. With no
    /// value, or one that maps to unknown, workplace words in the title and location fill in: hybrid, then remote, then onsite.
    /// A title's words count only inside its workplace suffix ("- Remote", "(Hybrid)"), so "Remote Sensing Scientist" and
    /// "Hybrid Cloud Architect" name no mode; the location is read in full.
    /// </summary>
    private static Extracted<WorkplaceType>? Workplace(MappedPosting posting, LanguagePack pack, StructuredMapping mapping)
    {
        var (raw, path) = Text(posting.Fields, FieldTarget.WorkplaceType);
        var mapped = raw is null ? null : mapping.MapWorkplace(raw);
        var modes = new HashSet<WorkplaceType>();
        var paths = new List<string>();
        var title = posting.Fields.TryGetValue(FieldTarget.Title, out var titleField) ? titleField.Path : "title";
        foreach (var (text, at) in new[] { (TitleCleaner.WorkplaceSuffix(posting.Title, pack), title), Text(posting.Fields, FieldTarget.Location) })
        {
            var words = LanguagePack.Words(text ?? "");
            var named = pack.WorkplaceWords.Where(w => Contains(words, LanguagePack.Words(w))).Select(mapping.MapWorkplace)
                .OfType<WorkplaceType>().Where(m => m != WorkplaceType.Unknown).ToList();
            modes.UnionWith(named);
            paths.AddRange(named.Count > 0 ? [at] : []);
        }

        WorkplaceType? found = modes.Contains(WorkplaceType.Hybrid) ? WorkplaceType.Hybrid
            : modes.Contains(WorkplaceType.Remote) ? WorkplaceType.Remote
            : modes.Contains(WorkplaceType.Onsite) ? WorkplaceType.Onsite : null;
        if (mapped is { } value && value != WorkplaceType.Unknown)
        {
            var flags = found is { } other && other != value ? Caveats.Conflict : Caveats.None;
            return new(value, Origin.StructuredAts, path, "structured.workplace", Confidence.High, flags);
        }

        return found is { } derived ? new(derived, Origin.Derived, string.Join(", ", paths), "structured.workplace.tokens", Confidence.Medium, Caveats.None)
            : raw is null ? null
            : new(WorkplaceType.Unknown, Origin.StructuredAts, path, "structured.workplace", mapped is null ? Confidence.Low : Confidence.High, Caveats.None);
    }

    private static Extracted<EmploymentType>? Employment(IReadOnlyDictionary<FieldTarget, MappedField> fields, StructuredMapping mapping)
    {
        var (raw, path) = Text(fields, FieldTarget.EmploymentType);
        var mapped = raw is null ? null : mapping.MapEmploymentType(raw);
        return raw is null ? null
            : new(mapped ?? EmploymentType.Unknown, Origin.StructuredAts, path, "structured.employmentType", mapped is null ? Confidence.Low : Confidence.High, Caveats.None);
    }

    /// <summary>
    /// Splits on ";", " | ", " / ", " or " and line breaks, drops a leading or trailing workplace word with its separator
    /// ("Remote - US" and "US (Remote)" are "US", "Remote" alone goes) and repeats ignoring case, and keeps at most 20.
    /// </summary>
    private static Extracted<IReadOnlyList<string>>? Locations(IReadOnlyDictionary<FieldTarget, MappedField> fields, LanguagePack pack)
    {
        var (raw, path) = Text(fields, FieldTarget.Location);
        var places = new List<string>();
        var text = _locationSeparators.Aggregate(raw ?? "", (s, separator) => s.Replace(separator, "\n", StringComparison.OrdinalIgnoreCase));
        foreach (var part in text.Split('\n'))
        {
            var place = part.Trim();
            if (TitleCleaner.LeadingWorkplaceWord(place, pack) is { } word)
            {
                place = place[word.Length..].TrimStart(' ', '-', '\u2013', ',', ':').Trim();
            }

            place = WithoutTrailingWorkplaceWord(place, pack);
            if (place.Any(char.IsLetterOrDigit) && places.Count < MaxLocations && !places.Contains(place, StringComparer.OrdinalIgnoreCase))
            {
                places.Add(place);
            }
        }

        return places.Count == 0 ? null : new(places, Origin.StructuredAts, path, "structured.locations", Confidence.High, Caveats.None);
    }

    /// <summary>
    /// Drops the workplace words <paramref name="place"/> ends with, each with its separator ("USA - Remote", "US Remote") or
    /// its own brackets ("Denver, CO (Hybrid)"). One that shares its brackets with a place stays.
    /// </summary>
    private static string WithoutTrailingWorkplaceWord(string place, LanguagePack pack)
    {
        while (true)
        {
            var end = place.TrimEnd(')', ']', ' ');
            if (pack.WorkplaceWords.FirstOrDefault(w => end.EndsWith(w, StringComparison.OrdinalIgnoreCase)
                && (end.Length == w.Length || !char.IsLetterOrDigit(end[^(w.Length + 1)]))) is not { } word)
            {
                return place;
            }

            var rest = end[..^word.Length].TrimEnd();
            if (end.Length < place.Length && rest.Length > 0 && rest[^1] is not ('(' or '['))
            {
                return place;
            }

            place = rest.TrimEnd(' ', '-', '\u2013', '\u2014', ',', ':', '/', '|', '(', '[');
        }
    }

    /// <summary>The company field, else the board's display name, else its board key.</summary>
    private static Extracted<string> Company(IReadOnlyDictionary<FieldTarget, MappedField> fields, SourceRow source)
    {
        var (company, path) = Text(fields, FieldTarget.Company);
        return company is not null ? new(company.Trim(), Origin.StructuredAts, path, "structured.company", Confidence.High, Caveats.None)
            : !string.IsNullOrWhiteSpace(source.DisplayName) ? new(source.DisplayName.Trim(), Origin.Derived, "source.displayName", "structured.company", Confidence.Low, Caveats.None)
            : new(source.BoardKey, Origin.Derived, "source.boardKey", "structured.company", Confidence.Low, Caveats.None);
    }

    /// <summary>A field's text (a list's texts joined by line breaks) and its path; null when missing or blank.</summary>
    private static (string? Text, string Path) Text(IReadOnlyDictionary<FieldTarget, MappedField> fields, FieldTarget target)
    {
        if (!fields.TryGetValue(target, out var field))
        {
            return (null, "");
        }

        var text = field.Value switch
        {
            TextValue value => value.Text,
            ListValue list => string.Join('\n', list.Items.OfType<TextValue>().Select(t => t.Text)),
            _ => null,
        };
        return (string.IsNullOrWhiteSpace(text) ? null : text, field.Path);
    }

    private static bool Contains(IReadOnlyList<string> words, IReadOnlyList<string> phrase) =>
        phrase.Count > 0 && Enumerable.Range(0, Math.Max(0, words.Count - phrase.Count + 1)).Any(i => words.Skip(i).Take(phrase.Count).SequenceEqual(phrase));
}
