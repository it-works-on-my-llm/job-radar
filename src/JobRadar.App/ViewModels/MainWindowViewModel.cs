using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JobRadar.Core;
using JobRadar.Data;

namespace JobRadar.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    public const int PostingCount = 1000;

    public const string ReadyStatus = "Ready";

    public const string TooNewStatus = "This data was saved by a newer version of Job Radar. Install the newer version to open it.";

    private static readonly string[] _roles =
    [
        "Software Engineer",
        "Data Analyst",
        "Product Designer",
        "Site Reliability Engineer",
    ];

    public MainWindowViewModel()
    {
        Postings = Enumerable.Range(1, PostingCount)
            .Select(n => new Posting(n, $"{_roles[(n - 1) % _roles.Length]} #{n}", $"Company {n % 37}"))
            .ToList();
    }

    public string Title { get; } = AppInfo.Name;

    public IReadOnlyList<Posting> Postings { get; }

    [ObservableProperty]
    public partial Posting? SelectedPosting { get; set; }

    [ObservableProperty]
    public partial string Summary { get; set; } = "Nothing selected yet.";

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

    [RelayCommand]
    private void SelectFirst() => SelectedPosting = Postings[0];

    partial void OnSelectedPostingChanged(Posting? value) =>
        Summary = value is null ? "Nothing selected yet." : $"{value.Title} at {value.Company}";
}
