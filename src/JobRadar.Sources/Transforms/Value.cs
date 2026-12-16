using System.Collections.Immutable;
using System.Text.Json;

namespace JobRadar.Sources.Transforms;

/// <summary>The small typed value a field's path yields and its transforms work on.</summary>
public abstract record Value
{
    public static readonly Value Null = new NullValue();

    /// <summary>0 nodes give Null, 1 node its scalar, several nodes a List of their scalars.</summary>
    public static (Value Value, string? Note) FromNodes(IReadOnlyList<JsonElement> nodes)
    {
        if (nodes.Count < 2)
        {
            return nodes.Count == 0 ? (Null, null) : FromNode(nodes[0]);
        }

        var items = nodes.Select(FromNode).ToList();
        return (new ListValue([.. items.Select(i => i.Value)]), items.Select(i => i.Note).FirstOrDefault(n => n is not null));
    }

    private static (Value Value, string? Note) FromNode(JsonElement node) => node.ValueKind switch
    {
        JsonValueKind.String => (new TextValue(node.GetString() ?? ""), null),
        JsonValueKind.Number => (node.TryGetDecimal(out var number) ? new NumberValue(number) : new TextValue(node.GetRawText()), null),
        JsonValueKind.True => (new BoolValue(true), null),
        JsonValueKind.False => (new BoolValue(false), null),
        JsonValueKind.Null => (Null, null),
        _ => (Null, $"Expected a scalar, found {(node.ValueKind == JsonValueKind.Array ? "an array" : "an object")}."),
    };
}

public sealed record NullValue : Value;

public sealed record TextValue(string Text) : Value;

public sealed record NumberValue(decimal Number) : Value;

public sealed record BoolValue(bool Bool) : Value;

public sealed record DateValue : Value
{
    public DateValue(DateTimeOffset date) => Date = date.ToUniversalTime();

    public DateTimeOffset Date { get; }
}

/// <summary>Scalars only; a List never holds another List.</summary>
public sealed record ListValue(ImmutableArray<Value> Items) : Value;
