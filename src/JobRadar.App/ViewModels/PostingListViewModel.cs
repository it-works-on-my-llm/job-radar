using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using JobRadar.Data;
using JobRadar.Rating;

namespace JobRadar.App.ViewModels;

/// <summary>A view's postings and the active rule set's Curated threshold, as one read.</summary>
public sealed record PostingPage(IReadOnlyList<PostingListItem> Items, double Threshold);

/// <summary>
/// What the lists read and write. <see cref="Read"/> touches the database, so callers run it off the UI thread.
/// </summary>
public sealed record PostingData(Func<PostingView, PostingPage> Read, PostingStore Postings, PostingViewStore Views)
{
    public static PostingData From(PostingViewStore views, PostingStore postings, ScoreStore scores)
    {
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(scores);
        return new(view => new(views.ListPostings(view), Threshold(scores)), postings, views);
    }

    // The active rule set's threshold; it's required, so a loaded rule set always has one.
    private static double Threshold(ScoreStore scores) =>
        scores.GetActiveRuleSet() is { } rules ? RuleSet.Load(Encoding.UTF8.GetBytes(rules.Document)).Threshold ?? 0 : 0;
}

/// <summary>
/// One view's list: loads off the UI thread, keeps the selection by posting id across reloads, and filters the loaded
/// rows in memory. At most one load runs; reloads asked for meanwhile become one more load after it.
/// </summary>
public sealed partial class PostingListViewModel(PostingView view, PostingData data, TimeProvider time) : ObservableObject
{
    private List<PostingRowViewModel> _loaded = [];
    private Task _loading = Task.CompletedTask;
    private bool _again;
    private string _search = "";

    public PostingView View => view;

    [ObservableProperty]
    public partial IReadOnlyList<PostingRowViewModel> Rows { get; private set; } = [];

    [ObservableProperty]
    public partial PostingRowViewModel? Selected { get; set; }

    [ObservableProperty]
    public partial string Header { get; private set; } = "";

    /// <summary>Shown instead of the list when the view has no postings; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial string EmptyMessage { get; private set; } = "";

    public bool IsEmpty => EmptyMessage.Length > 0;

    /// <summary>True once the first load has finished.</summary>
    [ObservableProperty]
    public partial bool IsLoaded { get; private set; }

    /// <summary>Loads the view again, or queues one more load if one is running. Call on the UI thread.</summary>
    public Task ReloadAsync()
    {
        if (!_loading.IsCompleted)
        {
            _again = true;
            return _loading;
        }

        return _loading = LoadAsync();
    }

    /// <summary>Shows the loaded rows that match <paramref name="search"/>, keeping the selection if it still shows.</summary>
    public void Filter(string search) => Show(search, Selected?.Id);

    private async Task LoadAsync()
    {
        do
        {
            _again = false;
            var keep = Selected?.Id;
            try
            {
                var page = await Task.Run(() => data.Read(view));
                var now = time.GetUtcNow();
                _loaded = [.. page.Items.Select(item => new PostingRowViewModel(item, now))];
                var threshold = page.Threshold.ToString("0.##", CultureInfo.CurrentCulture);
                var count = _loaded.Count == 1 ? "1 posting" : string.Create(CultureInfo.CurrentCulture, $"{_loaded.Count:N0} postings");
                Header = view == PostingView.Curated ? $"{count} scoring {threshold} or more" : count;
                EmptyMessage = _loaded.Count > 0 ? "" : view == PostingView.Curated ? $"Nothing scores {threshold} or more right now." : "No postings yet.";
            }
#pragma warning disable CA1031 // A failed read keeps the rows already shown; the header says so.
            catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
            {
                Header = "Couldn't load the postings.";
            }

            Show(_search, keep);
            IsLoaded = true;
        }
        while (_again);
    }

    private void Show(string search, long? keep)
    {
        _search = search;
        Rows = string.IsNullOrWhiteSpace(search) ? _loaded : [.. _loaded.Where(row => row.Matches(search.Trim()))];
        Selected = Rows.FirstOrDefault(row => row.Id == keep);
    }
}
