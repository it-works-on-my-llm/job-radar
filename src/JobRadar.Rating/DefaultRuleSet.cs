using System.Text;
using JobRadar.Data;

namespace JobRadar.Rating;

/// <summary>
/// The starter rule set shipped with the app (Defaults/default-rules.json, embedded): leaves out postings that don't fit
/// the profile's titles, level, work modes or places, and scores the rest by how well they fit those and its pay, how new
/// they are and the pay and benefits they mention, with a Curated threshold of 60.
/// </summary>
public static class DefaultRuleSet
{
    private const string ResourceName = "JobRadar.Rating.Defaults.default-rules.json";

    private static readonly byte[] _document = Read();

    /// <summary>The embedded document's bytes, as shipped; a fresh copy each time.</summary>
    public static byte[] Document => [.. _document];

    /// <summary>The embedded document, loaded and validated.</summary>
    public static RuleSetDocument Load() => RuleSet.Load(_document);

    /// <summary>
    /// Installs and activates the starter rules when no rule-set version exists at all. When any version exists, active
    /// or not, nothing changes: a user's own rules are never replaced or reactivated. Returns the active version, or
    /// null when none is active.
    /// </summary>
    public static async Task<long?> EnsureInstalledAsync(ScoreStore store, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var rules = Load();
        await store.AddFirstRuleSetVersionAsync(rules.Name ?? "", Encoding.UTF8.GetString(_document), now, cancellationToken).ConfigureAwait(false);
        return store.GetActiveRuleSet()?.Version;
    }

    private static byte[] Read()
    {
        using var stream = typeof(DefaultRuleSet).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded resource {ResourceName} is missing.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }
}
