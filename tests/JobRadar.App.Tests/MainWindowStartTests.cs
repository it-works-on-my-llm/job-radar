using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;
using JobRadar.Data;

namespace JobRadar.App.Tests;

public sealed class MainWindowStartTests
{
    [AvaloniaFact]
    public async Task StartRunsOffTheUiThreadShowingEachStepThenReady()
    {
        var model = new MainWindowViewModel();
        var window = new MainWindow { DataContext = model };
        window.Show();
        var status = window.FindControl<TextBlock>("StatusText");
        Assert.NotNull(status);
        Assert.Equal(("Status", AutomationLiveSetting.Polite), (AutomationProperties.GetName(status), AutomationProperties.GetLiveSetting(status)));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool? onUiThread = null;

        var starting = model.StartAsync(async progress =>
        {
            onUiThread = Dispatcher.UIThread.CheckAccess();
            progress.Report("Opening the database");
            await gate.Task;
        });
        await Until(() => model.Status == "Opening the database...");
        Assert.Equal("Opening the database...", status.Text);

        gate.SetResult();
        await starting;

        Assert.False(onUiThread);
        Assert.Equal(MainWindowViewModel.ReadyStatus, model.Status);
    }

    [AvaloniaFact]
    public async Task ATooNewDatabaseShowsTheNewerVersionMessage()
    {
        var model = new MainWindowViewModel();

        await model.StartAsync(_ => throw new SchemaTooNewException());

        Assert.Equal("This data was saved by a newer version of Job Radar. Install the newer version to open it.", model.Status);
    }

    [AvaloniaFact]
    public async Task AnyOtherFailureShowsItsTypeName()
    {
        var model = new MainWindowViewModel();

        await model.StartAsync(_ => Task.FromException(new IOException("disk")));

        Assert.Equal("Job Radar couldn't open its data. (IOException)", model.Status);
    }

    // Runs the UI thread's queued work, such as posted progress, until the condition holds or five seconds pass.
    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        Assert.True(condition(), "Timed out waiting.");
    }
}
