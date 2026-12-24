using System.Text;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;
using JobRadar.Core;
using JobRadar.Data;
using JobRadar.Rating;

namespace JobRadar.App;

/// <summary>
/// The --smoke mode: opens the main window, waits for it to render, checks that the instance lock
/// refuses a second holder, waits for the app host to start in the temporary data folder with the
/// starter rules active and for the empty All view to load, then shows the Profile tab and checks that nothing is set, the Sources tab and checks its empty message, and
/// the Settings tab and checks its starting values and the Credits tab and checks its version and credits, and exits with 0 on success.
/// </summary>
internal static class SmokeRun
{
    public const string Argument = "--smoke";

    public const string ExpectedEmptyText = "No postings yet.";

    private const int TimeoutExitCode = 2;

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

    private static Timer? _watchdog;

    /// <summary>The temporary folder the smoke run's instance lock is in.</summary>
    public static string? LockDirectory { get; set; }

    public static void StartWatchdog() =>
        _watchdog = new Timer(
            _ =>
            {
                Console.Error.WriteLine($"FAIL: no result after {_timeout.TotalSeconds} seconds");
                Environment.Exit(TimeoutExitCode);
            },
            null,
            _timeout,
            Timeout.InfiniteTimeSpan);

    public static void Attach(MainWindow window, IClassicDesktopStyleApplicationLifetime desktop, MainWindowViewModel model, AppHost host)
    {
        // Opened, then two animation frames: the second callback runs after the first frame rendered.
        window.Opened += (_, _) =>
            window.RequestAnimationFrame(_ =>
                window.RequestAnimationFrame(_ =>
                    Dispatcher.UIThread.InvokeAsync(() => FinishAsync(window, desktop, model, host))));
    }

    private static async Task FinishAsync(MainWindow window, IClassicDesktopStyleApplicationLifetime desktop, MainWindowViewModel model, AppHost host)
    {
        var code = CheckLock();
        if (code == 0)
        {
            code = await CheckStartedAsync(window, model, host);
        }

        desktop.Shutdown(code);
    }

    // Waits without blocking the UI thread until startup ends and the All view has loaded, then checks the rules (read
    // off the UI thread) and the empty list: the temporary data folder has no postings.
    private static async Task<int> CheckStartedAsync(MainWindow window, MainWindowViewModel model, AppHost host)
    {
        while (model.Status == "Starting" || model.Status.EndsWith("...", StringComparison.Ordinal))
        {
            await Task.Delay(50);
        }

        if (model.Status != MainWindowViewModel.ReadyStatus)
        {
            return Fail($"startup ended with '{model.Status}'");
        }

        var rules = await Task.Run(() => host.Scores?.GetActiveRuleSet()?.Name);
        if (rules != "Starter")
        {
            return Fail($"the active rule set is '{rules}', expected the starter rules");
        }

        while (model.Current is not { IsLoaded: true })
        {
            await Task.Delay(50);
        }

        if (model.Current.View != PostingView.All || window.PostingList.ItemCount != 0 || !window.EmptyText.IsVisible
            || window.EmptyText.Text != ExpectedEmptyText)
        {
            return Fail($"the All view shows {window.PostingList.ItemCount} rows and '{window.EmptyText.Text}', expected none and '{ExpectedEmptyText}'");
        }

        window.Tabs.SelectedItem = window.ProfileTab;
        while (model.Profile is not { IsLoaded: true })
        {
            await Task.Delay(50);
        }

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var profile = window.ProfilePage;
        if (!profile.TitlesBox.IsEffectivelyVisible || profile.TitlesBox.Text is { Length: > 0 } || profile.FromChoice.SelectedIndex != 0 || profile.FromChoice.ItemCount != ProfileForm.LevelNames.Count)
        {
            return Fail($"the Profile tab shows the titles '{profile.TitlesBox.Text}' and level {profile.FromChoice.SelectedIndex} of {profile.FromChoice.ItemCount}, expected nothing set");
        }

        window.Tabs.SelectedItem = window.SourcesTab;
        while (model.Sources is not { IsLoaded: true })
        {
            await Task.Delay(50);
        }

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var empty = window.SourcesPage.BoardsEmptyText;
        if (!empty.IsEffectivelyVisible || empty.Text != SourcesViewModel.EmptyText || window.SourcesPage.BoardList.ItemCount != 0)
        {
            return Fail($"the Sources tab shows {window.SourcesPage.BoardList.ItemCount} boards and '{empty.Text}', expected none and '{SourcesViewModel.EmptyText}'");
        }

        window.Tabs.SelectedItem = window.SettingsTab;
        while (model.Settings is not { IsLoaded: true })
        {
            await Task.Delay(50);
        }

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var page = window.SettingsPage;
        var starter = Encoding.UTF8.GetString(DefaultRuleSet.Document);
        if (!page.RulesBox.IsEffectivelyVisible || page.DaysBox.Text != "7" || page.ThresholdBox.Text != "60" || page.RulesBox.Text != starter)
        {
            return Fail($"the Settings tab shows {page.DaysBox.Text} days, threshold {page.ThresholdBox.Text} and {page.RulesBox.Text?.Length} characters of rules, expected 7, 60 and the starter rules");
        }

        window.Tabs.SelectedItem = window.CreditsTab;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var version = window.CreditsPage.VersionText;
        if (!version.IsEffectivelyVisible || version.Text != CreditsViewModel.VersionText || AppInfo.Version == AppInfo.UnknownVersion)
        {
            return Fail($"the Credits tab shows the version '{version.Text}', expected '{CreditsViewModel.VersionText}' with a known version");
        }

        var credits = window.CreditsPage.BoardCredits;
        if (!credits.IsEffectivelyVisible || credits.ItemCount == 0 || credits.ItemCount != host.Credits.Distinct(StringComparer.Ordinal).Count())
        {
            return Fail($"the Credits tab shows {credits.ItemCount} credits, expected one per board system");
        }

        Console.WriteLine(
            $"PASS: instance lock held, started with the starter rules active, All view empty with '{ExpectedEmptyText}', Profile with nothing set, Sources empty with '{SourcesViewModel.EmptyText}', " +
            "Settings with 7 days, threshold 60 and the starter rules, " +
            $"Credits with '{version.Text}' and {credits.ItemCount} board systems");
        return 0;
    }

    private static int CheckLock()
    {
        if (LockDirectory is null)
        {
            return Fail("the instance lock wasn't taken");
        }

        using var second = InstanceLock.TryAcquire(LockDirectory);
        return second is null ? 0 : Fail("a second instance lock was granted while the first was held");
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine($"FAIL: {message}");
        return 1;
    }
}
