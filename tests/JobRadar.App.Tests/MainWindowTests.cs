using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;

namespace JobRadar.App.Tests;

public sealed class MainWindowTests
{
    [AvaloniaFact]
    public void ListShowsEveryPostingThroughTheCompiledBinding()
    {
        var window = new MainWindow { DataContext = new MainWindowViewModel() };
        window.Show();

        var list = window.FindControl<ListBox>("PostingList");
        Assert.NotNull(list);

        var firstText = list.ContainerFromIndex(0)?
            .GetVisualDescendants()
            .OfType<TextBlock>()
            .FirstOrDefault()?
            .Text;

        Assert.Equal(SmokeRun.ExpectedFirstItemText, firstText);
        Assert.Equal(MainWindowViewModel.PostingCount, list.ItemCount);
    }
}
