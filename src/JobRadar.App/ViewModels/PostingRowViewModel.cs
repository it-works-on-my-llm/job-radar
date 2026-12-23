using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using JobRadar.Data;

namespace JobRadar.App.ViewModels;

/// <summary>One posting in a list, as shown: score, title, company, place, age, state and the excluded marker.</summary>
public sealed partial class PostingRowViewModel : ObservableObject
{
    /// <summary>Shown in place of a score for a posting the active rules haven't scored.</summary>
    public const string Unscored = "\u2014";

    public PostingRowViewModel(PostingListItem item, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(item);
        Item = item;
        State = item.State;
        // Rounded down, so a shown score is never above the real one and a row reading at or above the threshold is Curated.
        ScoreText = item.Score is { } score ? Math.Floor(score).ToString("0", CultureInfo.CurrentCulture) : Unscored;
        Age = AgeText(now - (item.EffectiveAt ?? item.FirstSeenAt));
        Details = string.Join(", ", new[] { item.Company, item.FirstLocation, Workplace(item.Workplace) }.Where(s => !string.IsNullOrEmpty(s)));
    }

    public PostingListItem Item { get; }

    public long Id => Item.Id;

    public string Title => Item.Title;

    /// <summary>Company, first location and workplace, those that are known.</summary>
    public string Details { get; }

    public string ScoreText { get; }

    public string Age { get; }

    public bool Excluded => Item.Excluded == true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName), nameof(SaveText), nameof(SaveTip), nameof(SaveName), nameof(DismissText), nameof(DismissTip), nameof(DismissName))]
    public partial PostingState State { get; set; }

    /// <summary>What the detail pane's Save button does to this posting now; the tooltip adds the key, the name the title.</summary>
    public string SaveText => State == PostingState.Saved ? "Unsave" : "Save";

    public string SaveTip => $"{SaveText} (S)";

    public string SaveName => $"{SaveText} {Title}";

    /// <summary>As <see cref="SaveText"/>, for the Dismiss button.</summary>
    public string DismissText => State == PostingState.Dismissed ? "Bring back" : "Dismiss";

    public string DismissTip => $"{DismissText} (D)";

    public string DismissName => $"{DismissText} {Title}";

    /// <summary>What a screen reader says for the row: title, company, score and state.</summary>
    public string AccessibleName =>
        string.Join(", ", new[] { Title, Item.Company, Item.Score is null ? "unscored" : $"score {ScoreText}", State.ToString(), Excluded ? "excluded" : null }
            .Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>Whether the title, company or location contains <paramref name="query"/>, ignoring case and accents.</summary>
    public bool Matches(string query)
    {
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        return new[] { Title, Item.Company, Item.FirstLocation }
            .Any(text => text is not null && compare.IndexOf(text, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
    }

    /// <summary>"12 min", "3 h" or "2 d", with the number in the current culture.</summary>
    internal static string AgeText(TimeSpan age) =>
        age < TimeSpan.FromHours(1) ? string.Create(CultureInfo.CurrentCulture, $"{Math.Max(0, (int)age.TotalMinutes):N0} min")
        : age < TimeSpan.FromDays(1) ? string.Create(CultureInfo.CurrentCulture, $"{(int)age.TotalHours:N0} h")
        : string.Create(CultureInfo.CurrentCulture, $"{(int)age.TotalDays:N0} d");

    internal static string? Workplace(int? code) => code switch
    {
        1 => "Remote",
        2 => "Hybrid",
        3 => "On-site",
        _ => null,
    };
}
