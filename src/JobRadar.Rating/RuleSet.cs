using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace JobRadar.Rating;

/// <summary>Loads rule-set documents.</summary>
public static class RuleSet
{
    /// <summary>
    /// Reads a rule set, throwing <see cref="InvalidDataException"/> on malformed JSON, unknown members and enum values
    /// given as numbers. A rule type or value function this version doesn't know fails with a message that a newer
    /// Job Radar is needed.
    /// </summary>
    public static RuleSetDocument Load(byte[] json)
    {
        ArgumentNullException.ThrowIfNull(json);
        RuleSetDocument? document;
        try
        {
            using (var parsed = JsonDocument.Parse(json))
            {
                var unknown = CheckKinds(parsed.RootElement);
                if (unknown.Count > 0)
                {
                    throw new InvalidDataException($"The rule set isn't valid: {string.Join(" ", unknown)}");
                }
            }

            document = JsonSerializer.Deserialize(json, RuleSetJsonContext.Default.RuleSetDocument);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The rule set isn't valid: {exception.Message}", exception);
        }

        return document ?? throw new InvalidDataException("The rule set isn't valid: The rule set is empty.");
    }

    // A rule type or value function this version doesn't know means a newer document, so it gets its own message.
    private static List<string> CheckKinds(JsonElement root)
    {
        var errors = new List<string>();
        void Check(JsonElement item, string at, string key, JsonTypeInfo info, string what)
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (!item.TryGetProperty(key, out var kind) || kind.ValueKind != JsonValueKind.String)
            {
                errors.Add($"{at}/{key}: is missing.");
            }
            // Every type passed here carries [JsonPolymorphic], so its PolymorphismOptions are always set.
            else if (!info.PolymorphismOptions!.DerivedTypes.Any(d => (string?)d.TypeDiscriminator == kind.GetString()))
            {
                errors.Add($"{at}/{key}: \"{kind.GetString()}\" isn't a {what} this version knows; the rule set needs a newer Job Radar.");
            }
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            return errors;
        }

        if (root.TryGetProperty("knockouts", out var knockouts) && knockouts.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var knockout in knockouts.EnumerateArray())
            {
                Check(knockout, $"/knockouts/{i++}", "type", RuleSetJsonContext.Default.Knockout, "knock-out type");
            }
        }

        if (root.TryGetProperty("factors", out var factors) && factors.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var factor in factors.EnumerateArray())
            {
                var at = $"/factors/{i++}";
                Check(factor, at, "type", RuleSetJsonContext.Default.Factor, "factor type");
                if (factor.ValueKind == JsonValueKind.Object && factor.TryGetProperty("value", out var value))
                {
                    Check(value, $"{at}/value", "fn", RuleSetJsonContext.Default.ValueFunction, "value function");
                }
            }
        }

        return errors;
    }
}
