using System.Collections.Frozen;
using System.Collections.Immutable;
using JobRadar.Extraction.Packs;

namespace JobRadar.Rating;

/// <summary>A knock-out ready to evaluate; <see cref="Companies"/> holds company keys, empty for a textConcept knock-out.</summary>
public sealed record CompiledKnockout(Knockout Rule, FrozenSet<string> Companies);

/// <summary>A factor ready to evaluate; <see cref="Companies"/> holds company keys, empty unless it's a companyList factor.</summary>
public sealed record CompiledFactor(Factor Rule, ValueEvaluator Value, FrozenSet<string> Companies);

/// <summary>A validated rule set compiled for scoring: frozen term index, company keys and value evaluators.</summary>
public sealed class ScoringPlan
{
    private ScoringPlan(string name, double threshold, ConceptMatcher matcher, ImmutableArray<CompiledKnockout> knockouts, ImmutableArray<CompiledFactor> factors)
    {
        Name = name;
        Threshold = threshold;
        Matcher = matcher;
        Knockouts = knockouts;
        Factors = factors;
    }

    public string Name { get; }

    public double Threshold { get; }

    public ConceptMatcher Matcher { get; }

    public ImmutableArray<CompiledKnockout> Knockouts { get; }

    public ImmutableArray<CompiledFactor> Factors { get; }

    /// <summary>
    /// A company name as a key: normalized, tokenized, symbols dropped, folded and joined by single spaces, so
    /// "Acme, Inc." and "ACME Inc" are both "acme inc".
    /// </summary>
    public static string CompanyKey(string name) => string.Join(' ', LanguagePack.Words(name));

    /// <summary>Compiles a rule set, throwing <see cref="InvalidDataException"/> if <see cref="RuleSet.Validate"/> reports anything.</summary>
    public static ScoringPlan Compile(RuleSetDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var errors = RuleSet.Validate(document);
        if (errors.Count > 0)
        {
            throw new InvalidDataException($"The rule set isn't valid: {string.Join(" ", errors)}");
        }

        // Validated, so every list and member the plan reads is present; the fallbacks below never apply.
        var terms = (document.Concepts ?? [])
            .SelectMany(c => (c?.Terms ?? []).Select(t => new TermEntry(c?.Id ?? "", t, [.. LanguagePack.Words(t)])))
            .Where(e => e.Tokens.Length > 0) // A term of symbols only, such as "#", can never match.
            .GroupBy(e => e.Tokens[0], StringComparer.Ordinal)
            .ToFrozenDictionary(g => g.Key, g => g.OrderByDescending(e => e.Tokens.Length).ToImmutableArray(), StringComparer.Ordinal);
        var knockouts = (document.Knockouts ?? []).Select(k => new CompiledKnockout(
            k ?? throw new InvalidOperationException("A validated knock-out is null."),
            k is CompanyListKnockout { Companies: { } list } ? Keys(list) : FrozenSet<string>.Empty));
        var factors = (document.Factors ?? []).Select(f => new CompiledFactor(
            f ?? throw new InvalidOperationException("A validated factor is null."),
            Evaluator(f.Value),
            f is CompanyListFactor { Companies: { } list } ? Keys(list) : FrozenSet<string>.Empty));
        return new(document.Name ?? "", document.Threshold ?? 0, new(terms), [.. knockouts], [.. factors]);
    }

    private static FrozenSet<string> Keys(IReadOnlyList<string> companies) => companies.Select(CompanyKey).ToFrozenSet(StringComparer.Ordinal);

    private static ValueEvaluator Evaluator(ValueFunction? fn) => fn switch
    {
        PiecewiseLinearFunction { Points: { } points } => new PiecewiseLinearEvaluator([.. points.Select(p => (p[0], p[1]))]),
        DecayFunction { Shape: { } shape, Origin: { } origin, Offset: { } offset, Scale: { } scale, Decay: { } decay } =>
            new DecayEvaluator(shape, origin, offset, scale, decay),
        TableFunction { Values: { } values, Default: { } fallback } => new TableEvaluator(values.ToFrozenDictionary(StringComparer.Ordinal), fallback),
        SaturationFunction { K: { } k } => new SaturationEvaluator(k),
        BooleanFunction => new BooleanEvaluator(),
        _ => throw new InvalidOperationException("A validated value function is incomplete."),
    };
}
