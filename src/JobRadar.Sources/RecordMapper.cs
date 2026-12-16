using System.Globalization;
using System.Text.Json;
using JobRadar.Sources.Transforms;

namespace JobRadar.Sources;

/// <summary>A field's final value, with the path it came from and any notes from its steps.</summary>
public sealed record MappedField(Value Value, string Path, IReadOnlyList<string> Notes);

/// <summary>
/// One posting. Fields holds every mapped target, including the three required ones, with provenance.
/// Text targets hold Text, postedAt and updatedAt a Date, salaryMin and salaryMax a Number, or Null.
/// </summary>
public sealed record MappedPosting(string SourceJobId, string Title, string ListingUrl, IReadOnlyDictionary<FieldTarget, MappedField> Fields);

public sealed record SkippedRecord(int Index, IReadOnlyList<string> Reasons);

public sealed record MapResult(IReadOnlyList<MappedPosting> Records, IReadOnlyList<SkippedRecord> Skipped, bool Truncated);

/// <summary>Maps the records in one response to postings. Never throws on response content.</summary>
public static class RecordMapper
{
    private static readonly FieldTarget[] _required = [FieldTarget.SourceJobId, FieldTarget.Title, FieldTarget.ListingUrl];

    public static MapResult Map(CompiledDefinition definition, JsonElement responseRoot, TransformContext context)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var records = definition.Records.Records(responseRoot);
        var postings = new List<MappedPosting>();
        var skipped = new List<SkippedRecord>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < Math.Min(records.Count, definition.MaxRecords); i++)
        {
            var fields = definition.Fields.ToDictionary(f => f.Target, f => MapField(f, records[i], context));
            var reasons = _required.Select(t => Missing(t, fields.GetValueOrDefault(t))).OfType<string>().ToList();
            if (reasons.Count == 0 && !seen.Add(Text(fields[FieldTarget.SourceJobId])))
            {
                reasons.Add("Duplicate sourceJobId.");
            }

            if (reasons.Count > 0)
            {
                skipped.Add(new(i, reasons));
                continue;
            }

            postings.Add(new(Text(fields[FieldTarget.SourceJobId]), Text(fields[FieldTarget.Title]), Text(fields[FieldTarget.ListingUrl]), fields));
        }

        return new(postings, skipped, records.Count > definition.MaxRecords);
    }

    private static MappedField MapField(CompiledField field, JsonElement record, TransformContext context)
    {
        var notes = new List<string>();
        var (initial, note) = Value.FromNodes(field.Path.Evaluate(record));
        AddNote(notes, note);
        var output = field.Transforms.Run(initial, context);
        notes.AddRange(output.Notes);
        var (value, typeNote) = ToTargetType(field.Target, output.Value);
        AddNote(notes, typeNote);
        return new(value, field.Path.Text, notes);
    }

    private static (Value, string?) ToTargetType(FieldTarget target, Value value)
    {
        var name = Name(target);
        switch (target)
        {
            case FieldTarget.PostedAt or FieldTarget.UpdatedAt:
                return value is DateValue or NullValue ? (value, null) : (Value.Null, $"{name} needs a date; add parseIsoDate or parseUnix*.");
            case FieldTarget.SalaryMin or FieldTarget.SalaryMax:
                return value is NumberValue or NullValue ? (value, null) : (Value.Null, $"{name} needs a number.");
        }

        var (text, note) = value switch
        {
            TextValue or NullValue => (value, null),
            NumberValue n => (new TextValue(n.Number.ToString(CultureInfo.InvariantCulture)), $"{name} converted from a number."),
            BoolValue b => (new TextValue(b.Bool ? "true" : "false"), $"{name} converted from a boolean."),
            _ => (Value.Null, $"{name} needs text."),
        };
        var isUrl = target is FieldTarget.ListingUrl or FieldTarget.ApplyUrl;
        return isUrl && text is TextValue t && !IsHttpUrl(t.Text) ? (Value.Null, $"{name} must be an absolute http or https URL.") : (text, note);
    }

    private static string? Missing(FieldTarget target, MappedField? field) =>
        field is { Value: TextValue t } && !string.IsNullOrWhiteSpace(t.Text)
            ? null
            : field is { Notes.Count: > 0 } ? $"{Name(target)} is missing: {string.Join(" ", field.Notes)}" : $"{Name(target)} is missing.";

    private static bool IsHttpUrl(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp);

    private static string Text(MappedField field) => field.Value is TextValue t ? t.Text : "";

    private static string Name(FieldTarget target) => JsonNamingPolicy.CamelCase.ConvertName(target.ToString());

    private static void AddNote(List<string> notes, string? note)
    {
        if (note is not null)
        {
            notes.Add(note);
        }
    }
}
