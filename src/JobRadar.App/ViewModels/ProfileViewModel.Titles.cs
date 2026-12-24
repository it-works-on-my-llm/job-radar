using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JobRadar.Rating;

namespace JobRadar.App.ViewModels;

/// <summary>A suggested title's button: its text, its accessible name, and the command that adds it.</summary>
public sealed record SuggestedTitle(string Title, string Text, string Name, IRelayCommand Add);

// "Check titles": how the titles as typed do against the stored postings, and other names those jobs go by.
public sealed partial class ProfileViewModel
{
    public const string NoTitlesText = "Type a job title first.";
    public const string NoPostingsText = "There are no postings yet. Add a board in Sources first.";
    public const string CheckFailedText = "Couldn't check your titles. Try again.";

    // What a check looks at besides the postings.
    private static readonly HashSet<string> _checked = new([nameof(Titles), nameof(AvoidTitles), nameof(LevelFrom), nameof(LevelTo)], StringComparer.Ordinal);

    // Each check and each edit gets a number, so a check that finishes after an edit shows nothing.
    private int _check;
    private int? _running;
    private bool _keepsCheck;

    /// <summary>What the last check came to, in a sentence. The one text about it that's announced.</summary>
    [ObservableProperty]
    public partial string CheckSummary { get; private set; } = "";

    /// <summary>A line for each title typed: how many postings fit it, and how many are related.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> TitleCounts { get; private set; } = [];

    /// <summary>The titles still suggested. Adding one takes it out.</summary>
    public ObservableCollection<SuggestedTitle> Suggestions { get; } = [];

    /// <summary>Why nothing more is suggested, once there are as many titles as a profile can have.</summary>
    [ObservableProperty]
    public partial string FullText { get; private set; } = "";

    // It stays on while it runs, so pressing it never takes keyboard focus away.
    [RelayCommand(CanExecute = nameof(CanEdit), AllowConcurrentExecutions = true)]
    private async Task CheckTitlesAsync()
    {
        if (!CanEdit() || _running == _check)
        {
            return;
        }

        ClearCheck();
        var profile = Form().ToDocument();
        if (profile.Titles is null)
        {
            CheckSummary = NoTitlesText;
            return;
        }

        var number = _check;
        _running = number;
        try
        {
            var check = await Task.Run(() => _data.Check(profile));
            if (number == _check)
            {
                ShowCheck(check);
            }
        }
#pragma warning disable CA1031 // A failed check is reported next to its button; nothing else depends on it.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            if (number == _check)
            {
                CheckSummary = CheckFailedText;
            }
        }
        finally
        {
            _running = _running == number ? null : _running;
        }
    }

    private void ShowCheck(TitleCheck check)
    {
        if (check.Postings == 0)
        {
            CheckSummary = NoPostingsText;
            return;
        }

        TitleCounts = [.. check.Titles.Select(InWords)];
        foreach (var (title, postings) in check.Suggestions)
        {
            Suggestions.Add(new(
                title, string.Create(CultureInfo.CurrentCulture, $"{title} ({postings:N0})"), $"Add {title}, {Counted(postings, "posting")}", new RelayCommand(() => AddTitle(title), CanEdit)));
        }

        StopWhenFull();
        CheckSummary = $"Checked {Counted(check.Titles.Count, "title")} against {Counted(check.Postings, "posting")}."
            + (Suggestions.Count > 0 ? $" {Counted(Suggestions.Count, "suggestion")}." : "");
    }

    /// <summary>Adds a suggested title on its own line, after what's typed, and keeps the rest of the check.</summary>
    private void AddTitle(string title)
    {
        if (!CanEdit() || Suggestions.FirstOrDefault(s => s.Title == title) is not { } added)
        {
            return;
        }

        KeepingCheck(() => Titles += (Titles.Length == 0 || Titles.EndsWith('\n') ? "" : Environment.NewLine) + title);
        Suggestions.Remove(added);
        StopWhenFull();
    }

    private void StopWhenFull()
    {
        if (Form().ToDocument().Titles is { Count: >= Profile.MaxTitles })
        {
            Suggestions.Clear();
            FullText = $"{Profile.MaxTitles} titles is the most a profile can have.";
        }
    }

    private void KeepingCheck(Action change)
    {
        _keepsCheck = true;
        try
        {
            change();
        }
        finally
        {
            _keepsCheck = false;
        }
    }

    private void ClearCheck()
    {
        _check++;
        (CheckSummary, TitleCounts, FullText) = ("", [], "");
        Suggestions.Clear();
    }

    private static string InWords(TitleCount count) => (count.Fits, count.Related) switch
    {
        (0, 0) => $"{count.Title}: no postings yet",
        (0, var related) => string.Create(CultureInfo.CurrentCulture, $"{count.Title}: fits none, related to {related:N0}"),
        (var fits, 0) => $"{count.Title}: fits {Counted(fits, "posting")}",
        var (fits, related) => string.Create(CultureInfo.CurrentCulture, $"{count.Title}: fits {Counted(fits, "posting")}, related to {related:N0}"),
    };

    private static string Counted(int count, string thing) => string.Create(CultureInfo.CurrentCulture, $"{count:N0} {thing}{(count == 1 ? "" : "s")}");
}
