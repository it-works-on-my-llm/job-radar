using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace JobRadar.Sources.Transforms;

/// <summary>What steps may depend on besides the value: the URL relative links resolve against.</summary>
public sealed record TransformContext(Uri BaseUrl);

public sealed record TransformOutput(Value Value, IReadOnlyList<string> Notes);

/// <summary>
/// A field's transforms, compiled once. Steps never throw: a problem gives Null plus a note, and
/// Null passes through every later step as Null.
/// </summary>
public sealed class TransformPipeline
{
    public const int MaxMatchInput = 65_536;

    // Strict ISO 8601 only, never the culture parser: a date, or a date-time with Z or an offset.
    private static readonly string[] _isoFormats =
    [
        "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
        "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz",
    ];

    private static readonly decimal _endMillis = new DateTimeOffset(2101, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    private readonly ImmutableArray<Step> _steps;

    private TransformPipeline(ImmutableArray<Step> steps) => _steps = steps;

    private delegate (Value Value, string? Note) Step(Value value, TransformContext context);

    /// <summary>
    /// NonBacktracking matching is linear in the input, so the timeout is infinite: finite timeouts
    /// hit a known .NET issue with this engine. Throws for constructs the engine doesn't support.
    /// </summary>
    public static Regex CompileMatch(string pattern) =>
        new(pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, Regex.InfiniteMatchTimeout);

    /// <summary>Compiles a validated field's transforms.</summary>
    public static TransformPipeline Compile(IReadOnlyList<Transform>? transforms) => new([.. (transforms ?? []).Select(ToStep)]);

    public TransformOutput Run(Value input, TransformContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var notes = new List<string>();
        var value = input;
        foreach (var step in _steps)
        {
            if (value is NullValue)
            {
                break;
            }

            (value, var note) = step(value, context);
            if (note is not null)
            {
                notes.Add(note);
            }
        }

        return new(value, notes);
    }

    private static Step ToStep(Transform transform) => transform.Op switch
    {
        TransformName.ToText => (v, _) => v switch
        {
            TextValue => (v, null),
            NumberValue n => Text(n.Number.ToString(CultureInfo.InvariantCulture)),
            BoolValue b => Text(b.Bool ? "true" : "false"),
            DateValue d => Text(d.Date.ToString("O", CultureInfo.InvariantCulture)),
            _ => Note("toString expects a single value."),
        },
        TransformName.Trim => TextStep("trim", s => Text(s.Trim())),
        TransformName.Lower => TextStep("lower", s => Text(s.ToLowerInvariant())),
        TransformName.First => (v, _) => v is ListValue list ? (list.Items.FirstOrDefault(Value.Null), null) : (v, null),
        TransformName.Join => (v, _) => Join(v, transform.Arg ?? ""),
        TransformName.Map => (v, _) => v is TextValue t && transform.Map?.TryGetValue(t.Text, out var mapped) == true ? Text(mapped) : (v, null),
        TransformName.Prefix => TextStep("prefix", s => Text(transform.Arg + s)),
        TransformName.AbsoluteUrl => (v, context) => TextStep("absoluteUrl", s => AbsoluteUrl(s, context.BaseUrl))(v, context),
        TransformName.ParseIsoDate => TextStep("parseIsoDate", s =>
            DateTimeOffset.TryParseExact(s, _isoFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
                ? (new DateValue(date), null)
                : Note("Not an ISO 8601 date.")),
        TransformName.ParseUnixSeconds => (v, _) => Unix(v, 1000m),
        TransformName.ParseUnixMillis => (v, _) => Unix(v, 1m),
        TransformName.Match => MatchStep(CompileMatch(transform.Arg ?? "")),
        TransformName.HtmlDecode => TextStep("htmlDecode", s => Text(WebUtility.HtmlDecode(s))),
        _ => throw new ArgumentException($"Unknown transform {transform.Op}.", nameof(transform)),
    };

    private static Step TextStep(string name, Func<string, (Value, string?)> apply) =>
        (v, _) => v is TextValue t ? apply(t.Text) : Note($"{name} expects text.");

    private static (Value, string?) Join(Value value, string separator)
    {
        var parts = new List<string>();
        foreach (var item in value is ListValue list ? list.Items : [value])
        {
            switch (item)
            {
                case TextValue t:
                    parts.Add(t.Text);
                    break;
                case NumberValue n:
                    parts.Add(n.Number.ToString(CultureInfo.InvariantCulture));
                    break;
                case NullValue:
                    break;
                default:
                    return Note("join expects text or numbers.");
            }
        }

        return Text(string.Join(separator, parts));
    }

    private static (Value, string?) AbsoluteUrl(string text, Uri baseUrl) =>
        Uri.TryCreate(baseUrl, text, out var url) && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
            ? Text(url.AbsoluteUri)
            : Note("Not an http or https URL.");

    private static (Value, string?) Unix(Value value, decimal millisPerUnit)
    {
        var number = value switch
        {
            NumberValue n => n.Number,
            TextValue t when decimal.TryParse(t.Text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => (decimal?)null,
        };
        if (number is not { } units)
        {
            return Note("Expected a Unix timestamp.");
        }

        return units < 0 || units >= _endMillis / millisPerUnit
            ? Note("Unix timestamp outside 1970 to 2100.")
            : (new DateValue(DateTimeOffset.UnixEpoch.AddTicks((long)(units * millisPerUnit * TimeSpan.TicksPerMillisecond))), null);
    }

    private static Step MatchStep(Regex regex)
    {
        var hasGroups = regex.GetGroupNumbers().Length > 1;
        return TextStep("match", s =>
        {
            var match = regex.Match(s.Length > MaxMatchInput ? s[..MaxMatchInput] : s);
            var group = hasGroups ? match.Groups[1] : match;
            return match.Success && group.Success ? Text(group.Value) : (Value.Null, null);
        });
    }

    private static (Value, string?) Text(string text) => (new TextValue(text), null);

    private static (Value, string?) Note(string note) => (Value.Null, note);
}
