using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;

namespace JobRadar.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow { DataContext = new MainWindowViewModel() };
            desktop.MainWindow = window;

            if (desktop.Args is { } args && args.Contains(SmokeRun.Argument, StringComparer.Ordinal))
            {
                SmokeRun.Attach(window, desktop);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
