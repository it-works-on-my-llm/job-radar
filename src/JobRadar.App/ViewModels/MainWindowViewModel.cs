using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JobRadar.Core;
using JobRadar.Data;

namespace JobRadar.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    public const string ReadyStatus = "Ready";

    public const string TooNewStatus = "This data was saved by a newer version of Job Radar. Install the newer version to open it.";

    public const string WriteFailedStatus = "Couldn't save that change.";

    private readonly TimeProvider _time;
    private PostingListViewModel? _all;
    private PostingListViewModel? _curated;
    private readonly HashSet<long> _newCurated = [];
    private bool _profileCardHidden;

    public MainWindowViewModel(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    public string Title { get; } = AppInfo.Name;

    /// <summary>Opens a confirmed http or https address in the browser; the app sets it to the window's launcher.</summary>
    public Func<Uri, Task> OpenUri { get; set; } = _ => Task.CompletedTask;

    /// <summary>The selected posting's details, null until the data is open.</summary>
    [ObservableProperty]
    public partial PostingDetailViewModel? Detail { get; private set; }

    /// <summary>The list on show, null until the data is open.</summary>
    [ObservableProperty]
    public partial PostingListViewModel? Current { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllView), nameof(IsCuratedView))]
    public partial PostingView CurrentView { get; private set; }

    public bool IsAllView
    {
        get => CurrentView == PostingView.All;
        set => Choose(value, PostingView.All);
    }

    public bool IsCuratedView
    {
        get => CurrentView == PostingView.Curated;
        set => Choose(value, PostingView.Curated);
    }

    /// <summary>The tab on show, by position; Postings is the first.</summary>
    [ObservableProperty]
    public partial int SelectedTab { get; set; }

    /// <summary>How many new Curated postings arrived since the banner was last answered, in words; empty for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewCurated))]
    public partial string NewCuratedText { get; private set; } = "";

    public bool HasNewCurated => NewCuratedText.Length > 0;

    /// <summary>The Sources page, null until the data is open.</summary>
    [ObservableProperty]
    public partial SourcesViewModel? Sources { get; private set; }

    /// <summary>The Profile page, null until the data is open.</summary>
    [ObservableProperty]
    public partial ProfileViewModel? Profile { get; private set; }

    /// <summary>
    /// Whether Postings asks the person to set up their profile: once the profile is known to be empty, until one is saved
    /// or "Not now" hides it for this run.
    /// </summary>
    public bool ShowsProfileCard => Profile is { IsLoaded: true, IsEmpty: true } && !_profileCardHidden;

    /// <summary>The Settings page, null until the data is open.</summary>
    [ObservableProperty]
    public partial SettingsViewModel? Settings { get; private set; }

    /// <summary>The Credits page, there from the start as it needs no stored data; null in the designer.</summary>
    public CreditsViewModel? Credits { get; init; }

    /// <summary>Filters the list on show as it's typed.</summary>
    [ObservableProperty]
    public partial string Search { get; set; } = "";

    /// <summary>The status line: each startup step, then "Ready" or why the data couldn't be opened.</summary>
    [ObservableProperty]
    public partial string Status { get; set; } = "Starting";

    /// <summary>
    /// Runs <paramref name="start"/> on the thread pool, never on the UI thread, showing each step it reports, then
    /// "Ready". A database from a newer version, or any other failure, shows a message instead and nothing else runs.
    /// </summary>
    public async Task StartAsync(Func<IProgress<string>, Task> start)
    {
        ArgumentNullException.ThrowIfNull(start);

        // Progress posts each step back to the UI thread it was created on.
        var progress = new Progress<string>(step => Status = $"{step}...");
        try
        {
            await Task.Run(() => start(progress));
            Status = ReadyStatus;
        }
        catch (SchemaTooNewException)
        {
            Status = TooNewStatus;
        }
#pragma warning disable CA1031 // Any failure to start is shown in the status line rather than crashing the window.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            Status = $"Job Radar couldn't open its data. ({exception.GetType().Name})";
        }
    }

    /// <summary>Shows the stored postings once the data is open, starting with All, and the boards, settings and profile when given.</summary>
    public Task ShowAsync(PostingData data, SourcesData? sources = null, SettingsData? settings = null, ProfileData? profile = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        (_all, _curated) = (new(PostingView.All, data, _time), new(PostingView.Curated, data, _time));
        _all.WriteFailed += OnWriteFailed;
        _curated.WriteFailed += OnWriteFailed;
        _all.WriteSucceeded += OnWriteSucceeded;
        _curated.WriteSucceeded += OnWriteSucceeded;
        _all.SelectionChanged += OnSelectionChanged;
        _curated.SelectionChanged += OnSelectionChanged;
        Detail = new(data.ReadDetail, uri => OpenUri(uri));
        Current = CurrentView == PostingView.All ? _all : _curated;
        var loading = new List<Task> { Current.ReloadAsync() };
        if (sources is not null)
        {
            Sources = new(sources, _time);
            Sources.WriteFailed += OnWriteFailed;
            Sources.WriteSucceeded += OnWriteSucceeded;
            loading.Add(Sources.ReloadAsync());
        }

        if (settings is not null)
        {
            Settings = new(settings);
            Settings.WriteFailed += OnWriteFailed;
            Settings.WriteSucceeded += OnWriteSucceeded;
            loading.Add(Settings.LoadAsync());
        }

        if (profile is not null)
        {
            Profile = new(profile);
            Profile.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(ProfileViewModel.IsLoaded) or nameof(ProfileViewModel.IsEmpty))
                {
                    OnPropertyChanged(nameof(ShowsProfileCard));
                }
            };
            Profile.WriteFailed += OnWriteFailed;
            Profile.WriteSucceeded += OnWriteSucceeded;
            loading.Add(Profile.LoadAsync());
        }

        return Task.WhenAll(loading);
    }

    /// <summary>Reloads the list on show, the posting shown beside it, the boards and the profile's notices. Safe on any thread: it posts to the UI thread.</summary>
    public void OnPostingsChanged() => OnPostingsChanged([]);

    /// <summary>As <see cref="OnPostingsChanged()"/>, and adds these postings to the banner; one it already counts isn't counted again.</summary>
    public void OnPostingsChanged(IReadOnlyList<long> newCurated) => Dispatcher.UIThread.Post(() =>
    {
        _newCurated.UnionWith(newCurated);
        NewCuratedText = _newCurated.Count switch
        {
            0 => "",
            1 => "1 new Curated posting",
            var count => string.Create(CultureInfo.CurrentCulture, $"{count:N0} new Curated postings"),
        };
        _ = Current?.ReloadAsync();
        _ = Detail?.RefreshAsync();
        _ = Sources?.ReloadAsync();
        _ = Profile?.RefreshAsync();
    });

    /// <summary>Shows <paramref name="view"/>, filtered by the current search, and reloads it.</summary>
    public Task SwitchTo(PostingView view)
    {
        CurrentView = view;
        if ((view == PostingView.All ? _all : _curated) is not { } list)
        {
            return Task.CompletedTask;
        }

        Current = list;
        list.Filter(Search);
        return list.ReloadAsync();
    }

    /// <summary>Opens the Curated list on the Postings tab and clears the banner.</summary>
    [RelayCommand]
    private Task ShowNewCurated()
    {
        DismissNewCurated();
        SelectedTab = 0;
        return SwitchTo(PostingView.Curated);
    }

    [RelayCommand]
    private void DismissNewCurated()
    {
        _newCurated.Clear();
        NewCuratedText = "";
    }

    /// <summary>Opens the Profile tab, the second one.</summary>
    [RelayCommand]
    private void SetUpProfile() => SelectedTab = 1;

    [RelayCommand]
    private void HideProfileCard()
    {
        _profileCardHidden = true;
        OnPropertyChanged(nameof(ShowsProfileCard));
    }

    [RelayCommand]
    private Task ShowAll() => SwitchTo(PostingView.All);

    [RelayCommand]
    private Task ShowCurated() => SwitchTo(PostingView.Curated);

    partial void OnSearchChanged(string value) => Current?.Filter(value);

    private void OnWriteFailed(object? sender, EventArgs e) => Status = WriteFailedStatus;

    // Only the failed-save message is cleared; a startup message stays.
    private void OnWriteSucceeded(object? sender, EventArgs e)
    {
        if (Status == WriteFailedStatus)
        {
            Status = ReadyStatus;
        }
    }

    partial void OnCurrentChanged(PostingListViewModel? value) => _ = Detail?.ShowAsync(value?.Selected);

    // The pane follows the selection of the list on show.
    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (sender is PostingListViewModel list && list == Current)
        {
            _ = Detail?.ShowAsync(list.Selected);
        }
    }

    // A radio button reports both the one checked and the one unchecked; only the checked one switches.
    private void Choose(bool chosen, PostingView view)
    {
        if (chosen && view != CurrentView)
        {
            _ = SwitchTo(view);
        }
    }
}
