using System.Text;
using System.Text.Json;
using JobRadar.Data;
using JobRadar.Sources.RichText;

namespace JobRadar.Rating;

/// <summary>
/// Scores postings at ingest: the app passes <see cref="Score"/> to PostingIngest. Each rule-set version is loaded and
/// compiled once. A posting that fails to score is left out so the batch is kept, and <paramref name="onSkipped"/>
/// hears its id and the exception type, never its text. Ingest runs on the single writer, so the cached plan needs no lock.
/// The profile can be swapped at any time; a batch being scored keeps the one it started with.
/// </summary>
public sealed class IngestScorer(Action<string>? onSkipped = null)
{
    private (long Version, ScoringPlan Plan)? _cached;
    private volatile CompiledProfile _profile = CompiledProfile.Empty;

    /// <summary>What postings are compared with from the next batch on; empty until it's set.</summary>
    public CompiledProfile Profile
    {
        get => _profile;
        set => _profile = value ?? throw new ArgumentNullException(nameof(value));
    }

    public IReadOnlyList<PostingScore> Score(RuleSetVersion rules, IReadOnlyList<ScoringCandidate> postings, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(postings);
        if (_cached is not { } cached || cached.Version != rules.Version)
        {
            try
            {
                cached = (rules.Version, ScoringPlan.Compile(RuleSet.Load(Encoding.UTF8.GetBytes(rules.Document))));
                _cached = cached;
            }
            catch (InvalidDataException exception)
            {
                onSkipped?.Invoke($"Rule set version {rules.Version} didn't load ({exception.GetType().Name}); {postings.Count} postings weren't scored.");
                return [];
            }
        }

        var profile = _profile;
        var scores = new List<PostingScore>(postings.Count);
        foreach (var posting in postings)
        {
            try
            {
                var result = Scorer.Score(cached.Plan, profile, Input(posting), asOf);
                scores.Add(new(posting.PostingId, result.Score, result.Curated, result.Excluded, ScoreExplanation.StaticPoints(result), asOf, ScoreExplanation.Encode(result)));
            }
#pragma warning disable CA1031 // One posting's failure must not lose the batch; it's reported and left unscored.
            catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
            {
                onSkipped?.Invoke($"Posting {posting.PostingId} wasn't scored ({exception.GetType().Name}).");
            }
        }

        return scores;
    }

    /// <summary>The scorer's input from stored columns, decoding the 0004 workplace and salary-period codes.</summary>
    private static ScoringInput Input(ScoringCandidate p) => new(
        p.Title,
        Description(p.DescriptionData),
        p.Company,
        p.Workplace switch { 0 => "unknown", 1 => "remote", 2 => "hybrid", 3 => "onsite", _ => null },
        p.SalaryMinMinor,
        p.SalaryMaxMinor,
        p.SalaryCurrency,
        p.SalaryPeriod switch { 1 => "year", 2 => "month", 3 => "week", 4 => "day", 5 => "hour", _ => null },
        p.EffectiveAt is { } at ? DateTimeOffset.FromUnixTimeSeconds(at) : null)
    {
        Locations = Locations(p.Locations),
    };

    /// <summary>The stored locations; none when there are none or they can't be read.</summary>
    internal static IReadOnlyList<string> Locations(string? json)
    {
        try
        {
            using var document = JsonDocument.Parse(json ?? "[]");
            return [.. document.RootElement.EnumerateArray().Select(location => location.GetString() ?? "")];
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>The description's text, one block per line; empty when there's none or it can't be decoded.</summary>
    private static string Description(byte[]? data) =>
        data is not null && RichDocumentCodec.TryDecode(data, out var document) ? string.Join('\n', PlainText.Flatten(document).Select(b => b.Text)) : "";
}
