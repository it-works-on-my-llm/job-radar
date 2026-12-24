using JobRadar.Core;

namespace JobRadar.App.ViewModels;

/// <summary>The Credits page: the app's version, where postings and the app's data tables come from, and its license. The README lists the same sources.</summary>
public sealed class CreditsViewModel(IEnumerable<string> boardCredits)
{
    public const string DataTables =
        "ISO 4217 minor units (facts, project-authored list): how many decimal digits each currency's minor unit has, checked against the list the ISO 4217 maintenance agency publishes.";

    public const string WordLists =
        "Place names, abbreviations and level words (facts, project-authored lists): the states, provinces and countries, the short forms such as \"RN\" and the words such as \"senior\" that Job Radar knows when it compares a posting with your profile.";

    public const string Ownership = "Postings belong to the companies and boards that publish them. Job Radar isn't affiliated with any of them.";

    public const string License = "Job Radar is released under the MIT License. Third-party notices are in THIRD-PARTY-NOTICES.txt, included with the app.";

    /// <summary>The app's name and version, for bug reports.</summary>
    public static string VersionText { get; } = $"{AppInfo.Name} {AppInfo.Version}";

    /// <summary>Each board system's credit line once, in order; two definitions can share one.</summary>
    public IReadOnlyList<string> Boards { get; } = [.. boardCredits.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}
