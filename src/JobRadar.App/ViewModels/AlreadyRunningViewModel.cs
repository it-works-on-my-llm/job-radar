using CommunityToolkit.Mvvm.Input;
using JobRadar.Core;

namespace JobRadar.App.ViewModels;

/// <summary>The notice a second launch shows before exiting.</summary>
/// <param name="exit">Ends the app with the given exit code.</param>
public sealed partial class AlreadyRunningViewModel(Action<int> exit)
{
    public string Title { get; } = AppInfo.Name;

    public string Message { get; } = $"{AppInfo.Name} is already running.";

    [RelayCommand]
    private void Ok() => exit(0);
}
