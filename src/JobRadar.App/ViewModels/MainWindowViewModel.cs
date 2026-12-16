using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JobRadar.Core;

namespace JobRadar.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    public const int PostingCount = 1000;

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

    [RelayCommand]
    private void SelectFirst() => SelectedPosting = Postings[0];

    partial void OnSelectedPostingChanged(Posting? value) =>
        Summary = value is null ? "Nothing selected yet." : $"{value.Title} at {value.Company}";
}
