using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using JobRadar.Extraction.Text;
using JobRadar.Extraction.Titles;

namespace JobRadar.Rating;

/// <summary>Loads and validates rule-set documents.</summary>
public static class RuleSet
{
    public const int MaxFactors = 64;
    public const int MaxKnockouts = 32;
    public const int MaxConcepts = 200;
    public const int MaxTerms = 50;
    public const int MaxTermTokens = 8;

    /// <summary>The largest document read, in bytes (1 MB); a larger one is rejected before it's parsed.</summary>
    public const int MaxBytes = 1024 * 1024;

    internal const string CurrencyMessage = "must be a 3-letter uppercase currency code such as USD.";

    // The keys each table factor may use.
    private static readonly Dictionary<Type, string[]> _keys = new()
    {
        [typeof(WorkModeFactor)] = ["remote", "hybrid", "onsite", "unknown"],
        [typeof(TitleMatchFactor)] = ["strong", "partial", "none"],
        [typeof(WantedWorkModeFactor)] = ["wanted", "other", "unknown"],
    };

    // The value functions each factor type may use.
    private static readonly Dictionary<Type, string[]> _allowed = new()
    {
        [typeof(TextConceptsFactor)] = ["saturation"],
        [typeof(WorkModeFactor)] = ["table"],
        [typeof(SalaryFactor)] = ["piecewiseLinear"],
        [typeof(AgeFactor)] = ["decay", "piecewiseLinear"],
        [typeof(CompanyListFactor)] = ["boolean"],
        [typeof(TitleMatchFactor)] = ["table"],
        [typeof(LevelFitFactor)] = ["piecewiseLinear"],
        [typeof(WantedWorkModeFactor)] = ["table"],
        [typeof(PayAgainstMinimumFactor)] = ["piecewiseLinear"],
    };

    /// <summary>
    /// Reads and validates a rule set, throwing <see cref="InvalidDataException"/> with every problem found. A rule
    /// type or value function this version doesn't know fails with a message that a newer Job Radar is needed.
    /// </summary>
    public static RuleSetDocument Load(byte[] json) =>
        TryLoad(json, out var document, out var errors, out var cause)
            ? document
            : throw new InvalidDataException($"The rule set isn't valid: {string.Join(" ", errors)}", cause);

    /// <summary>
    /// Reads and validates a rule set. When it isn't valid, returns false with one entry per problem, in the words
    /// <see cref="Load"/> throws; a document that can't be parsed has just the parser's.
    /// </summary>
    public static bool TryLoad(byte[] json, [NotNullWhen(true)] out RuleSetDocument? document, out IReadOnlyList<string> errors) =>
        TryLoad(json, out document, out errors, out _);

    /// <summary>
    /// <paramref name="json"/> with its threshold's value replaced and every other character kept. The document must be
    /// one that loads; the result still has to be validated.
    /// </summary>
    public static string WithThreshold(string json, double threshold)
    {
        ArgumentNullException.ThrowIfNull(json);
        var bytes = Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(bytes);
        (int Start, int End)? value = null;
        while (reader.Read())
        {
            // The last one, should the document name it twice: that's the one loading reads.
            if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1 && reader.ValueTextEquals("threshold"u8) && reader.Read())
            {
                value = ((int)reader.TokenStartIndex, (int)reader.BytesConsumed);
            }
        }

        return value is var (start, end)
            ? $"{Encoding.UTF8.GetString(bytes, 0, start)}{threshold.ToString(CultureInfo.InvariantCulture)}{Encoding.UTF8.GetString(bytes, end, bytes.Length - end)}"
            : throw new InvalidDataException("The rule set has no threshold.");
    }

    private static bool TryLoad(
        byte[] json, [NotNullWhen(true)] out RuleSetDocument? document, out IReadOnlyList<string> errors, out JsonException? cause)
    {
        ArgumentNullException.ThrowIfNull(json);
        (document, cause) = (null, null);
        if (json.Length > MaxBytes)
        {
            errors = ["The rule set is larger than 1 MB."];
            return false;
        }

        try
        {
            using (var parsed = JsonDocument.Parse(json))
            {
                errors = CheckKinds(parsed.RootElement);
                if (errors.Count > 0)
                {
                    return false;
                }
            }

            var read = JsonSerializer.Deserialize(json, RuleSetJsonContext.Default.RuleSetDocument);
            errors = read is null ? ["The rule set is empty."] : Validate(read);
            document = errors.Count == 0 ? read : null;
            return document is not null;
        }
        catch (JsonException exception)
        {
            (errors, cause) = ([exception.Message], exception);
            return false;
        }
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
                else if (knockout is TitleMatchKnockout { AtLeast: not (TitleFit.Partial or TitleFit.Strong) })
                {
                    Add($"{at}/atLeast", "must be partial or strong.");
                }
                else if (knockout is LevelRangeKnockout range)
                {
                    CheckSteps($"{at}/stepsAbove", range.StepsAbove, Add);
                    CheckSteps($"{at}/stepsBelow", range.StepsBelow, Add);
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

                CheckMissing($"{at}/missing", factor.Missing, Add);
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
                    case SalaryFactor salary:
                        if (!IsCurrency(salary.Currency))
                        {
                            Add($"{at}/currency", CurrencyMessage);
                        }

                        if (salary.Bound is null)
                        {
                            Add($"{at}/bound", "is missing.");
                        }

                        break;
                    case PayAgainstMinimumFactor { Bound: null }:
                        Add($"{at}/bound", "is missing.");
                        break;
                    case CompanyListFactor list:
                        CheckCompanies($"{at}/companies", list.Companies, Add);
                        break;
                }

                if (factor.Value is null)
                {
                    Add($"{at}/value", "is missing.");
                    continue;
                }

                var fn = Discriminator(RuleSetJsonContext.Default.ValueFunction, factor.Value.GetType());
                var allowed = _allowed[factor.GetType()];
                if (!allowed.Contains(fn))
                {
                    var type = Discriminator(RuleSetJsonContext.Default.Factor, factor.GetType());
                    Add($"{at}/value", $"a {type} factor can't use {fn}; use {string.Join(" or ", allowed)}.");
                }

                CheckFunction($"{at}/value", factor.Value, _keys.GetValueOrDefault(factor.GetType()), Add);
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

    /// <summary>Whether any knock-out or factor compares postings with the person's profile.</summary>
    public static bool UsesProfile(RuleSetDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return (document.Knockouts ?? []).Any(k => k is TitleMatchKnockout or AvoidTitlesKnockout or LevelRangeKnockout or WorkModesKnockout or PlacesKnockout)
            || (document.Factors ?? []).Any(f => f is TitleMatchFactor or LevelFitFactor or WantedWorkModeFactor or PayAgainstMinimumFactor);
    }

    internal static bool IsCurrency(string? code) => code is { Length: 3 } && code.All(char.IsAsciiLetterUpper);

    private static void CheckSteps(string at, int? steps, Action<string, string> add)
    {
        if (steps is not >= 0 || steps >= Profile.Levels.Count)
        {
            add(at, $"must be from 0 to {Profile.Levels.Count - 1}.");
        }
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

    private static void CheckMissing(string at, MissingPolicy? missing, Action<string, string> add)
    {
        if (missing?.Policy is null)
        {
            add(missing is null ? at : $"{at}/policy", "is missing.");
        }
        else if (missing.Value is not null && missing.Policy == MissingMode.Penalize)
        {
            add($"{at}/value", "is only allowed with the neutral policy.");
        }
        else if (missing.Value is { } neutral && !Unit(neutral))
        {
            add($"{at}/value", "must be from 0 to 1.");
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

    private static void CheckFunction(string at, ValueFunction fn, string[]? keys, Action<string, string> add)
    {
        switch (fn)
        {
            case PiecewiseLinearFunction { Points: var points }:
                if (points is not { Count: >= 2 and <= 32 })
                {
                    add($"{at}/points", "must have 2 to 32 points.");
                    break;
                }

                double? previous = null;
                for (var j = 0; j < points.Count; j++)
                {
                    if (points[j] is not [var x, var y])
                    {
                        add($"{at}/points/{j}", "must be [x, y].");
                        continue;
                    }

                    if (!Unit(y))
                    {
                        add($"{at}/points/{j}", "y must be from 0 to 1.");
                    }

                    if (x <= previous)
                    {
                        add($"{at}/points/{j}", "x must be greater than the previous point's x.");
                    }

                    previous = x;
                }

                break;
            case DecayFunction decay:
                if (decay.Shape is null)
                {
                    add($"{at}/shape", "is missing.");
                }

                if (decay.Origin is null)
                {
                    add($"{at}/origin", "is missing.");
                }

                if (decay.Offset is not >= 0.0)
                {
                    add($"{at}/offset", "must be 0 or more.");
                }

                if (decay.Scale is not > 0.0)
                {
                    add($"{at}/scale", "must be more than 0.");
                }

                if (decay.Decay is not (> 0.0 and < 1.0))
                {
                    add($"{at}/decay", "must be between 0 and 1, not either.");
                }

                break;
            case TableFunction table:
                if (table.Values is null)
                {
                    add($"{at}/values", "is missing.");
                }

                foreach (var (key, value) in table.Values ?? new Dictionary<string, double>())
                {
                    var where = $"{at}/values/{key.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal)}";
                    if (keys is not null && !keys.Contains(key))
                    {
                        add(where, $"isn't a key this factor knows; use {string.Join(", ", keys)}.");
                    }

                    if (!Unit(value))
                    {
                        add(where, "must be from 0 to 1.");
                    }
                }

                if (table.Default is not { } fallback || !Unit(fallback))
                {
                    add($"{at}/default", "must be from 0 to 1.");
                }

                break;
            case SaturationFunction { K: not > 0.0 }:
                add($"{at}/k", "must be more than 0.");
                break;
        }
    }

    private static bool Unit(double value) => value is >= 0.0 and <= 1.0;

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

    /// <summary>A factor's type as the document spells it, such as textConcepts or titleMatch.</summary>
    internal static string FactorType(Factor factor) => Discriminator(RuleSetJsonContext.Default.Factor, factor.GetType());

    // Every type passed here is a derived type registered with [JsonDerivedType] and a string discriminator.
    private static string Discriminator(JsonTypeInfo info, Type type) =>
        info.PolymorphismOptions?.DerivedTypes.FirstOrDefault(d => d.DerivedType == type).TypeDiscriminator is string name
            ? name
            : throw new InvalidOperationException($"{type.Name} has no type discriminator.");
}
