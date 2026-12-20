using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;
using JobRadar.Data;

namespace JobRadar.App;

public sealed class App : Application
{
    /// <summary>The instance lock this copy holds, kept for the app's lifetime; null in tests and the designer.</summary>
    internal InstanceLock? Instance { get; init; }

    /// <summary>True when another copy holds the instance lock: only the already-running notice is shown.</summary>
    internal bool AlreadyRunning { get; init; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (AlreadyRunning)
            {
                desktop.MainWindow = new AlreadyRunningWindow { DataContext = new AlreadyRunningViewModel(desktop.Shutdown) };
            }
            else
            {
                var window = new MainWindow { DataContext = new MainWindowViewModel() };
                desktop.MainWindow = window;

                if (desktop.Args is { } args && args.Contains(SmokeRun.Argument, StringComparer.Ordinal))
                {
                    SmokeRun.Attach(window, desktop);
                }
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
