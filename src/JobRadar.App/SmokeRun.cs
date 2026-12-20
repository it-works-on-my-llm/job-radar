using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;
using JobRadar.Data;

namespace JobRadar.App;

/// <summary>
/// The --smoke mode: opens the main window, waits for it to render, checks the
/// list and its compiled bindings and that the instance lock refuses a second holder, then exits
/// with 0 on success.
/// </summary>
internal static class SmokeRun
{
    public const string Argument = "--smoke";

    public const string ExpectedFirstItemText = "Software Engineer #1";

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

    public static void Attach(MainWindow window, IClassicDesktopStyleApplicationLifetime desktop)
    {
        // Opened, then two animation frames: the second callback runs after the first frame rendered.
        window.Opened += (_, _) =>
            window.RequestAnimationFrame(_ =>
                window.RequestAnimationFrame(_ =>
                    Dispatcher.UIThread.Post(() => desktop.Shutdown(Check(window)))));
    }

    private static int Check(MainWindow window)
    {
        var list = window.PostingList;

        if (list.ItemCount != MainWindowViewModel.PostingCount)
        {
            return Fail($"the list has {list.ItemCount} items, expected {MainWindowViewModel.PostingCount}");
        }

        var firstText = list.ContainerFromIndex(0)?
            .GetVisualDescendants()
            .OfType<TextBlock>()
            .FirstOrDefault()?
            .Text;

        if (firstText != ExpectedFirstItemText)
        {
            return Fail($"the first item shows '{firstText}', expected '{ExpectedFirstItemText}'");
        }

        var realized = list.GetRealizedContainers().Count();

        if (realized == 0 || realized >= MainWindowViewModel.PostingCount)
        {
            return Fail($"{realized} containers realized, so the list is not virtualized");
        }

        if (LockDirectory is null)
        {
            return Fail("the instance lock wasn't taken");
        }

        using (var second = InstanceLock.TryAcquire(LockDirectory))
        {
            if (second is not null)
            {
                return Fail("a second instance lock was granted while the first was held");
            }
        }

        Console.WriteLine(
            $"PASS: {list.ItemCount} items, first item '{firstText}', {realized} containers realized, instance lock held");
        return 0;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine($"FAIL: {message}");
        return 1;
    }
}
