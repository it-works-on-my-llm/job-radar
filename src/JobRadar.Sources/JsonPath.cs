using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace JobRadar.Sources;

/// <summary>Where and why a path failed to parse. Position counts characters from 0.</summary>
public sealed record JsonPathError(int Position, string Message);

/// <summary>
/// A strict subset of RFC 9535: <c>$</c>, then <c>.name</c>, <c>['name']</c>, <c>[n]</c> and <c>[*]</c>.
/// Parsed once; evaluation never throws and returns an empty list for anything missing.
/// </summary>
public sealed class JsonPath
{
    public const int MaxLength = 256;
    public const int MaxSegments = 32;

    private readonly ImmutableArray<Segment> _segments;

    private JsonPath(string text, ImmutableArray<Segment> segments) => (Text, _segments) = (text, segments);

    public string Text { get; }

    public static bool TryParse(string? text, out JsonPath? path, out JsonPathError? error)
    {
        (path, error) = Parse(text ?? "");
        return path is not null;
    }

    /// <summary>The nodes the path selects, in document order.</summary>
    public IReadOnlyList<JsonElement> Evaluate(JsonElement root)
    {
        List<JsonElement> nodes = [root];
        foreach (var segment in _segments)
        {
            var next = new List<JsonElement>();
            foreach (var node in nodes)
            {
                segment.Select(node, next);
            }

            nodes = next;
        }

        return nodes;
    }

    /// <summary>
    /// The records rule: the records path is evaluated on the response root. If it yields exactly one
    /// node and that node is an array, its elements are the records; otherwise the yielded nodes are.
    /// Field paths are then evaluated with each record as <c>$</c>.
    /// </summary>
    public IReadOnlyList<JsonElement> Records(JsonElement responseRoot)
    {
        var nodes = Evaluate(responseRoot);
        return nodes is [{ ValueKind: JsonValueKind.Array } array] ? [.. array.EnumerateArray()] : nodes;
    }

    private static (JsonPath?, JsonPathError?) Parse(string text)
    {
        if (text.Length > MaxLength)
        {
            return Fail(MaxLength, $"Paths are at most {MaxLength} characters.");
        }

        if (!text.StartsWith('$'))
        {
            return Fail(0, "A path must start with $.");
        }

        var segments = ImmutableArray.CreateBuilder<Segment>();
        var i = 1;
        while (i < text.Length)
        {
            var start = i;
            var (segment, error) = text[i] switch
            {
                '.' => DotName(text, ref i),
                '[' => Bracket(text, ref i),
                _ when char.IsWhiteSpace(text[i]) => (null, new JsonPathError(i, "Whitespace isn't allowed.")),
                _ => (null, new JsonPathError(i, "Expected '.' or '['.")),
            };
            if (segment is null)
            {
                return (null, error ?? new JsonPathError(start, "Expected '.' or '['."));
            }

            segments.Add(segment);
            if (segments.Count > MaxSegments)
            {
                return Fail(start, $"Paths have at most {MaxSegments} segments.");
            }
        }

        return (new JsonPath(text, segments.ToImmutable()), null);
    }

    private static (Segment?, JsonPathError?) DotName(string text, ref int i)
    {
        var start = ++i;
        if (i < text.Length && text[i] == '.')
        {
            return Error(i - 1, "Recursive descent (..) isn't supported.");
        }

        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '-'))
        {
            i++;
        }

        if (i == start)
        {
            return Error(start, "Expected a member name after '.'.");
        }

        return char.IsDigit(text[start])
            ? Error(start, "A name after '.' can't start with a digit; use ['name'].")
            : (new Name(text[start..i]), null);
    }

    private static (Segment?, JsonPathError?) Bracket(string text, ref int i)
    {
        var open = i++;
        if (i >= text.Length)
        {
            return Error(i, "Unclosed '['.");
        }

        Segment segment;
        switch (text[i])
        {
            case '\'':
                var name = new StringBuilder();
                for (i++; ; i++)
                {
                    if (i >= text.Length)
                    {
                        return Error(open, "Unterminated name.");
                    }

                    if (text[i] == '\'')
                    {
                        break;
                    }

                    if (text[i] == '\\')
                    {
                        if (i + 1 >= text.Length || text[i + 1] is not ('\'' or '\\'))
                        {
                            return Error(i, @"Only \' and \\ escapes are allowed.");
                        }

                        i++;
                    }

                    name.Append(text[i]);
                }

                if (name.Length == 0)
                {
                    return Error(open + 1, "Names can't be empty.");
                }

                i++;
                segment = new Name(name.ToString());
                break;
            case '*':
                i++;
                segment = Wildcard.Instance;
                break;
            case >= '0' and <= '9':
                var digits = i;
                while (i < text.Length && char.IsAsciiDigit(text[i]))
                {
                    i++;
                }

                if (text[digits] == '0' && i - digits > 1)
                {
                    return Error(digits, "Indexes can't have leading zeros.");
                }

                if (!int.TryParse(text.AsSpan(digits, i - digits), out var index))
                {
                    return Error(digits, "Index is too large.");
                }

                segment = new Index(index);
                break;
            case '"':
                return Error(i, "Use single quotes for names.");
            case '?':
                return Error(i, "Filters aren't supported.");
            case '-':
                return Error(i, "Negative indexes aren't supported.");
            case ':':
                return Error(i, "Slices aren't supported.");
            case ']':
                return Error(i, "Expected a name, index or * inside [ ].");
            default:
                return Error(i, char.IsWhiteSpace(text[i]) ? "Whitespace isn't allowed." : "Expected a name, index or * inside [ ].");
        }

        if (i >= text.Length)
        {
            return Error(i, "Unclosed '['.");
        }

        return text[i] switch
        {
            ']' => (segment, Advance(ref i)),
            ',' => Error(i, "Unions aren't supported."),
            ':' => Error(i, "Slices aren't supported."),
            _ when char.IsWhiteSpace(text[i]) => Error(i, "Whitespace isn't allowed."),
            _ => Error(i, "Expected ']'."),
        };
    }

    private static JsonPathError? Advance(ref int i)
    {
        i++;
        return null;
    }

    private static (Segment?, JsonPathError?) Error(int position, string message) => (null, new(position, message));

    private static (JsonPath?, JsonPathError?) Fail(int position, string message) => (null, new(position, message));

    private abstract record Segment
    {
        public abstract void Select(JsonElement node, List<JsonElement> into);
    }

    private sealed record Name(string Value) : Segment
    {
        public override void Select(JsonElement node, List<JsonElement> into)
        {
            if (node.ValueKind == JsonValueKind.Object && node.TryGetProperty(Value, out var child))
            {
                into.Add(child);
            }
        }
    }

    private sealed record Index(int Value) : Segment
    {
        public override void Select(JsonElement node, List<JsonElement> into)
        {
            if (node.ValueKind == JsonValueKind.Array && Value < node.GetArrayLength())
            {
                into.Add(node[Value]);
            }
        }
    }

    private sealed record Wildcard : Segment
    {
        public static readonly Wildcard Instance = new();

        public override void Select(JsonElement node, List<JsonElement> into)
        {
            if (node.ValueKind == JsonValueKind.Array)
            {
                into.AddRange(node.EnumerateArray());
            }
            else if (node.ValueKind == JsonValueKind.Object)
            {
                into.AddRange(node.EnumerateObject().Select(member => member.Value));
            }
        }
    }
}
