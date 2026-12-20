using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;

namespace JobRadar.App.Tests;

public sealed class AlreadyRunningWindowTests
{
    [AvaloniaFact]
    public void ShowsTheMessageAndOkExitsWithZero()
    {
        List<int> exits = [];
        var window = new AlreadyRunningWindow { DataContext = new AlreadyRunningViewModel(exits.Add) };
        window.Show();

        Assert.Equal("Job Radar is already running.", window.FindControl<TextBlock>("MessageText")?.Text);
        var ok = window.FindControl<Button>("OkButton");
        Assert.NotNull(ok);
        Assert.Equal("OK", AutomationProperties.GetName(ok));
        Assert.Empty(exits);

        // OK is the default button, so Enter presses it, as a click would.
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        Assert.Equal([0], exits);
    }

    [AvaloniaFact]
    public void ClickingOkExitsWithZero()
    {
        List<int> exits = [];
        var window = new AlreadyRunningWindow { DataContext = new AlreadyRunningViewModel(exits.Add) };
        window.Show();

        // The window sizes itself to its content after showing; let that layout run before finding the button's center.
        Dispatcher.UIThread.RunJobs();
        var ok = window.FindControl<Button>("OkButton");
        Assert.NotNull(ok);
        var center = ok.TranslatePoint(new Point(ok.Bounds.Width / 2, ok.Bounds.Height / 2), window);
        Assert.NotNull(center);

        window.MouseDown(center.Value, MouseButton.Left);
        window.MouseUp(center.Value, MouseButton.Left);

        Assert.Equal([0], exits);
    }
}
