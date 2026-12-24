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

    /// <summary>The services the main window starts when it opens; null in tests and the designer.</summary>
    internal AppHost? Host { get; init; }

    /// <summary>The data folder to use instead of the user's, as the smoke run does.</summary>
    internal string? DataDirectory { get; init; }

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
                var model = new MainWindowViewModel { Credits = Host is null ? null : new(Host.Credits) };
                var window = new MainWindow { DataContext = model };
                model.OpenUri = uri => window.Launcher.LaunchUriAsync(uri);
                desktop.MainWindow = window;
                if (Host is { } host)
                {
                    var folder = DataDirectory;
                    window.Opened += (_, _) => _ = StartAndShowAsync(model, host, folder);
                    host.PostingsChanged += (_, e) => model.OnPostingsChanged(e.NewCurated);
                }

                if (Host is { } smokeHost && desktop.Args is { } args && args.Contains(SmokeRun.Argument, StringComparer.Ordinal))
                {
                    SmokeRun.Attach(window, desktop, model, smokeHost);
                }
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    // Starts the host off the UI thread, then shows the stored postings once it's ready.
    private static async Task StartAndShowAsync(MainWindowViewModel model, AppHost host, string? folder)
    {
        await model.StartAsync(progress => host.StartAsync(folder, TimeProvider.System, progress));
        if (model.Status == MainWindowViewModel.ReadyStatus && host is { Views: { } views, Postings: { } postings, Scores: { } scores })
        {
            await model.ShowAsync(PostingData.From(views, postings, scores), SourcesData.From(host), SettingsData.From(host), ProfileData.From(host));
        }
    }
}
