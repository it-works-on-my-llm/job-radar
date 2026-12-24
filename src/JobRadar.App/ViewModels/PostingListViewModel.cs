using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JobRadar.Data;
using JobRadar.Rating;

namespace JobRadar.App.ViewModels;

/// <summary>
/// A view's postings, the active rule set's Curated threshold, and whether an empty page is only empty because the
/// dismissed postings were left out.
/// </summary>
public sealed record PostingPage(IReadOnlyList<PostingListItem> Items, double Threshold, bool OnlyDismissed = false);

/// <summary>
/// A posting's details, null when it's no longer stored, and from the rules that scored it, the Curated threshold and each
/// knock-out's reason by its id.
/// </summary>
public sealed record DetailPage(PostingDetail? Detail, double Threshold)
{
    public IReadOnlyDictionary<string, string> Reasons { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// What the lists and the detail pane read and write. <see cref="Read"/> and <see cref="ReadDetail"/> touch the
/// database, so callers run them off the UI thread. Read's second argument is whether All includes dismissed postings.
/// </summary>
public sealed record PostingData(Func<PostingView, bool, PostingPage> Read, PostingStore Postings, PostingViewStore Views, Func<long, DetailPage> ReadDetail)
{
    public static PostingData From(PostingViewStore views, PostingStore postings, ScoreStore scores)
    {
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(scores);
        return new((view, dismissed) => ReadPage(views, scores, view, dismissed), postings, views, id => ReadDetailPage(views, id));
    }

    private static PostingPage ReadPage(PostingViewStore views, ScoreStore scores, PostingView view, bool includeDismissed)
    {
        var items = views.ListPostings(view, includeDismissed);
        var onlyDismissed = items.Count == 0 && view == PostingView.All && !includeDismissed && views.ListPostings(view, includeDismissed: true).Count > 0;
        return new(items, Threshold(scores), onlyDismissed);
    }

    private static DetailPage ReadDetailPage(PostingViewStore views, long id)
    {
        var detail = views.GetPostingDetail(id);
        if (detail?.Rules is not { } active)
        {
            return new(detail, 0);
        }

        var rules = RuleSet.Load(Encoding.UTF8.GetBytes(active.Document));
        var reasons = (rules.Knockouts ?? []).OfType<Knockout>().ToDictionary(k => k.Id ?? "", k => k.Reason ?? "", StringComparer.Ordinal);
        return new(detail, rules.Threshold ?? 0) { Reasons = reasons };
    }

    // The active rule set's threshold; it's required, so a loaded rule set always has one.
    private static double Threshold(ScoreStore scores) =>
        scores.GetActiveRuleSet() is { } rules ? RuleSet.Load(Encoding.UTF8.GetBytes(rules.Document)).Threshold ?? 0 : 0;
}

/// <summary>
/// One view's list: loads off the UI thread, keeps the selection by posting id across reloads, and filters the loaded
/// rows in memory. At most one load runs; reloads asked for meanwhile become one more load after it. Saving,
/// dismissing and marking seen write off the UI thread; saving and dismissing then reload, as they can move rows
/// between lists, while marking seen only updates the row's state.
/// </summary>
public sealed partial class PostingListViewModel(PostingView view, PostingData data, TimeProvider time) : ObservableObject
{
    public const string OnlyDismissedText = "No postings to show. Turn on Show dismissed to see the ones you dismissed.";

    private List<PostingRowViewModel> _loaded = [];
    private Task _loading = Task.CompletedTask;
    private bool _again;
    private bool _showing;
    private string _search = "";
    private string _emptyMessage = "";
    private readonly HashSet<long> _viewed = [];

    /// <summary>Raised on the UI thread when a change couldn't be saved; the rows stay as they were.</summary>
    public event EventHandler? WriteFailed;

    /// <summary>Raised on the UI thread after a posting was saved, unsaved, dismissed or brought back; marking one seen isn't a change the user made.</summary>
    public event EventHandler? WriteSucceeded;

    /// <summary>
    /// Raised on the UI thread when <see cref="Selected"/> changed. Replacing the rows clears and restores the selection
    /// on the way, so that raises this once, when it's settled.
    /// </summary>
    public event EventHandler? SelectionChanged;

    public PostingView View => view;

    [ObservableProperty]
    public partial IReadOnlyList<PostingRowViewModel> Rows { get; private set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleSaveCommand))]
    public partial PostingRowViewModel? Selected { get; set; }

    /// <summary>Whether the All view includes dismissed postings. Off at every start; the Curated view never lists them.</summary>
    [ObservableProperty]
    public partial bool ShowDismissed { get; set; }

    [ObservableProperty]
    public partial string Header { get; private set; } = "";

    /// <summary>Shown instead of the list when the view has no postings or none match the search; empty otherwise.</summary>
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
                var includeDismissed = ShowDismissed;
                var page = await Task.Run(() => data.Read(view, includeDismissed));
                var now = time.GetUtcNow();
                _loaded = [.. page.Items.Select(item => new PostingRowViewModel(item, now))];
                var threshold = page.Threshold.ToString("0.##", CultureInfo.CurrentCulture);
                var count = _loaded.Count == 1 ? "1 posting" : string.Create(CultureInfo.CurrentCulture, $"{_loaded.Count:N0} postings");
                Header = view == PostingView.Curated ? $"{count} scoring {threshold} or more" : count;
                _emptyMessage = _loaded.Count > 0 ? ""
                    : view == PostingView.Curated ? $"Nothing scores {threshold} or more right now."
                    : page.OnlyDismissed ? OnlyDismissedText : "No postings yet.";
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
        _showing = true;
        _search = search;
        Rows = string.IsNullOrWhiteSpace(search) ? _loaded : [.. _loaded.Where(row => row.Matches(search.Trim()))];
        EmptyMessage = _loaded.Count > 0 && Rows.Count == 0 ? $"No postings match '{search.Trim()}'." : _emptyMessage;
        Selected = Rows.FirstOrDefault(row => row.Id == keep);
        _showing = false;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnShowDismissedChanged(bool value) => _ = ReloadAsync();

    // A dismissed posting would stay shown as Dismissed whether it's saved or not, so it's brought back first.
    private bool CanToggleSave() => Selected?.State != PostingState.Dismissed;

    /// <summary>Saves the selected posting, or unsaves it if it's saved.</summary>
    [RelayCommand(CanExecute = nameof(CanToggleSave))]
    private async Task ToggleSaveAsync()
    {
        if (Selected is { } row && await WriteAsync(() => data.Postings.SetPinnedAsync(row.Id, row.State != PostingState.Saved)))
        {
            WriteSucceeded?.Invoke(this, EventArgs.Empty);
            await ReloadAsync();
        }
    }

    /// <summary>
    /// Dismisses the selected posting, or brings it back if it's dismissed. While dismissed postings are hidden the row
    /// leaves the list, and the selection moves to the next row, or the previous at the end; otherwise it stays selected.
    /// </summary>
    [RelayCommand]
    private async Task DismissAsync()
    {
        if (Selected is not { } row || !await WriteAsync(() => data.Postings.SetDismissedAsync(row.Item.SeenKey, row.State != PostingState.Dismissed)))
        {
            return;
        }

        WriteSucceeded?.Invoke(this, EventArgs.Empty);
        var at = Rows.Select(r => r.Id).ToList().IndexOf(row.Id);
        if (!ShowDismissed && Selected?.Id == row.Id && at >= 0)
        {
            Selected = at + 1 < Rows.Count ? Rows[at + 1] : at > 0 ? Rows[at - 1] : null;
        }

        await ReloadAsync();
    }

    // Selecting a posting marks it seen, once per posting for as long as the list lives.
    partial void OnSelectedChanged(PostingRowViewModel? value)
    {
        if (value is not null && _viewed.Add(value.Id))
        {
            _ = MarkViewedAsync(value.Id);
        }

        if (!_showing)
        {
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // A reload may have replaced the row meanwhile, so the one updated is whichever is loaded for the posting now.
    private async Task MarkViewedAsync(long id)
    {
        if (await WriteAsync(() => data.Views.MarkViewedAsync(id, time.GetUtcNow())) &&
            _loaded.Find(row => row.Id == id) is { State: PostingState.New } row)
        {
            row.State = PostingState.Seen;
        }
    }

    // Runs a write on the thread pool; a failure raises WriteFailed and leaves everything as it was.
    private async Task<bool> WriteAsync(Func<Task> write)
    {
        try
        {
            await Task.Run(write);
            return true;
        }
#pragma warning disable CA1031 // A failed write is reported in the status line, not thrown at the key press.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            WriteFailed?.Invoke(this, EventArgs.Empty);
            return false;
        }
    }
}
