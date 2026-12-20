using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using JobRadar.Extraction.Text;

namespace JobRadar.Rating;

/// <summary>Loads and validates rule-set documents.</summary>
public static class RuleSet
{
    public const int MaxFactors = 64;
    public const int MaxKnockouts = 32;
    public const int MaxConcepts = 200;
    public const int MaxTerms = 50;
    public const int MaxTermTokens = 8;

    /// <summary>
    /// Reads and validates a rule set, throwing <see cref="InvalidDataException"/> with every problem found. A rule
    /// type or value function this version doesn't know fails with a message that a newer Job Radar is needed.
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

        var errors = document is null ? ["The rule set is empty."] : Validate(document);
        return document is { } loaded && errors.Count == 0 ? loaded : throw new InvalidDataException($"The rule set isn't valid: {string.Join(" ", errors)}");
    }

    /// <summary>Checks a rule set and reports every problem, each starting with its JSON Pointer: "/factors/2/maxPoints: ...".</summary>
    public static IReadOnlyList<string> Validate(RuleSetDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var errors = new List<string>();
        void Add(string at, string message) => errors.Add($"{at}: {message}");

        if (document.SchemaVersion != 1)
        {
            Add("/schemaVersion", "must be 1.");
        }

        if (string.IsNullOrWhiteSpace(document.Name))
        {
            Add("/name", "is missing.");
        }

        if (document.Threshold is not (>= 0.0 and <= 100.0))
        {
            Add("/threshold", "must be from 0 to 100.");
        }

        var conceptIds = new HashSet<string>(StringComparer.Ordinal);
        if (Limit("/concepts", document.Concepts, MaxConcepts, "concepts", Add) is { } concepts)
        {
            for (var i = 0; i < concepts.Count; i++)
            {
                var at = $"/concepts/{i}";
                var id = concepts[i]?.Id;
                if (string.IsNullOrWhiteSpace(id))
                {
                    Add($"{at}/id", "is missing.");
                }
                else if (!conceptIds.Add(id))
                {
                    Add($"{at}/id", $"\"{id}\" is used by another concept.");
                }

                var terms = concepts[i]?.Terms;
                if (terms is not { Count: > 0 })
                {
                    Add($"{at}/terms", "must list at least one term.");
                    continue;
                }

                if (terms.Count > MaxTerms)
                {
                    Add($"{at}/terms", $"has {terms.Count} terms; the limit is {MaxTerms}.");
                }

                for (var j = 0; j < terms.Count; j++)
                {
                    var tokens = terms[j] is { } term ? Tokenizer.Tokenize(Normalizer.Normalize(term)).Count : 0;
                    if (tokens is 0 or > MaxTermTokens)
                    {
                        Add($"{at}/terms/{j}", tokens == 0 ? "is empty." : $"has {tokens} tokens; the limit is {MaxTermTokens}.");
                    }
                }
            }
        }

        var ruleIds = new HashSet<string>(StringComparer.Ordinal);
        void CheckId(string at, string? id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                Add($"{at}/id", "is missing.");
            }
            else if (!ruleIds.Add(id))
            {
                Add($"{at}/id", $"\"{id}\" is used by another knock-out or factor.");
            }
        }

        void CheckConcept(string at, string? id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                Add(at, "is missing.");
            }
            else if (!conceptIds.Contains(id))
            {
                Add(at, $"names the concept \"{id}\", which isn't defined.");
            }
        }

        if (Limit("/knockouts", document.Knockouts, MaxKnockouts, "knock-outs", Add) is { } knockouts)
        {
            for (var i = 0; i < knockouts.Count; i++)
            {
                var at = $"/knockouts/{i}";
                var knockout = knockouts[i];
                CheckId(at, knockout?.Id);
                if (string.IsNullOrWhiteSpace(knockout?.Reason))
                {
                    Add($"{at}/reason", "is missing.");
                }

                if (knockout is CompanyListKnockout list)
                {
                    CheckCompanies($"{at}/companies", list.Companies, Add);
                }
                else if (knockout is TextConceptKnockout text)
                {
                    CheckConcept($"{at}/concept", text.Concept);
                    if (text.Fields is not { Count: > 0 } || text.Fields.Distinct().Count() != text.Fields.Count)
                    {
                        Add($"{at}/fields", "must list title, description or both, each once.");
                    }
                }
            }
        }

        if (Limit("/factors", document.Factors, MaxFactors, "factors", Add) is { } factors)
        {
            if (factors.Count == 0)
            {
                Add("/factors", "must list at least one factor.");
            }

            var total = 0.0;
            for (var i = 0; i < factors.Count; i++)
            {
                var at = $"/factors/{i}";
                var factor = factors[i];
                CheckId(at, factor?.Id);
                if (factor is null)
                {
                    continue;
                }

                if (factor.MaxPoints is > 0.0)
                {
                    total += factor.MaxPoints.Value;
                }
                else
                {
                    Add($"{at}/maxPoints", "must be more than 0.");
                }

                switch (factor)
                {
                    case TextConceptsFactor text:
                        if (text.Concepts is not { Count: > 0 })
                        {
                            Add($"{at}/concepts", "must list at least one concept.");
                        }

                        var named = text.Concepts ?? [];
                        for (var j = 0; j < named.Count; j++)
                        {
                            CheckConcept($"{at}/concepts/{j}", named[j]);
                        }

                        CheckWeights($"{at}/fieldWeights", text.FieldWeights, Add);
                        break;
                    case CompanyListFactor list:
                        CheckCompanies($"{at}/companies", list.Companies, Add);
                        break;
                }
            }

            if (Math.Abs(total - 100) > 0.01)
            {
                Add("/factors", $"maxPoints must add up to 100, not {total.ToString(CultureInfo.InvariantCulture)}.");
            }
        }

        return errors;
    }

    private static IReadOnlyList<T?>? Limit<T>(string at, IReadOnlyList<T?>? items, int limit, string what, Action<string, string> add)
    {
        if (items is null)
        {
            add(at, "is missing.");
        }
        else if (items.Count > limit)
        {
            add(at, $"has {items.Count} {what}; the limit is {limit}.");
        }
        return items;
    }

    private static void CheckCompanies(string at, IReadOnlyList<string>? companies, Action<string, string> add)
    {
        if (companies is not { Count: > 0 })
        {
            add(at, "must list at least one company.");
            return;
        }

        for (var j = 0; j < companies.Count; j++)
        {
            if (string.IsNullOrWhiteSpace(companies[j]))
            {
                add($"{at}/{j}", "is blank.");
            }
        }
    }

    private static void CheckWeights(string at, FieldWeights? weights, Action<string, string> add)
    {
        if (weights is null)
        {
            add(at, "is missing.");
            return;
        }

        if (weights.Title is < 0.0)
        {
            add($"{at}/title", "must be 0 or more.");
        }

        if (weights.Description is < 0.0)
        {
            add($"{at}/description", "must be 0 or more.");
        }

        if (weights.Title is not > 0.0 && weights.Description is not > 0.0)
        {
            add(at, "needs a weight above 0 for title or description.");
        }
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
