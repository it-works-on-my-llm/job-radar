using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;
using JobRadar.Sources;

namespace JobRadar.App.Tests;

public sealed class CreditsPageTests
{
    [AvaloniaFact]
    public async Task EveryDefinitionsCreditIsOnThePageOnceAndInTheReadme()
    {
        await using var host = new AppHost();
        var window = new MainWindow { DataContext = new MainWindowViewModel { Credits = new(host.Credits) } };
        window.Show();
        window.Tabs.SelectedItem = window.CreditsTab;
        Dispatcher.UIThread.RunJobs();
        var shown = window.CreditsPage.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        var readme = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "README.md"), TestContext.Current.CancellationToken);
        var sources = readme[readme.IndexOf("## Data sources", StringComparison.Ordinal)..readme.IndexOf("## License", StringComparison.Ordinal)];

        var definitions = BuiltInDefinitions.Load().Values;
        Assert.NotEmpty(definitions);
        Assert.All(definitions, d =>
        {
            Assert.Single(shown, d.Definition.Credit);
            Assert.Contains($"- {d.Definition.Credit}", sources, StringComparison.Ordinal);
        });
        Assert.Contains(
            "ISO 4217 minor units (facts, project-authored list): how many decimal digits each currency's minor unit has, checked against the list the ISO 4217 maintenance agency publishes.", shown);
        Assert.Contains($"- {CreditsViewModel.DataTables}", sources, StringComparison.Ordinal);
        Assert.Contains(
            "Place names, abbreviations and level words (facts, project-authored lists): the states, provinces and countries, the short forms such as \"RN\" and the words such as \"senior\" that Job Radar knows when it compares a posting with your profile.", shown);
        Assert.Contains($"- {CreditsViewModel.WordLists}", sources, StringComparison.Ordinal);
        Assert.Contains("Postings belong to the companies and boards that publish them. Job Radar isn't affiliated with any of them.", shown);
        Assert.Contains("Job Radar is released under the MIT License. Third-party notices are in THIRD-PARTY-NOTICES.txt, included with the app.", shown);
        Assert.DoesNotContain(window.CreditsPage.GetVisualDescendants(), v => v is HyperlinkButton or Image);
        window.Close();
    }

    [AvaloniaFact]
    public void ThePageStartsWithTheBuiltVersionAsSelectableText()
    {
        var built = typeof(CreditsPageTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "BuiltVersion").Value;
        Assert.False(string.IsNullOrEmpty(built));
        var window = new MainWindow { DataContext = new MainWindowViewModel { Credits = new([]) } };
        window.Show();
        window.Tabs.SelectedItem = window.CreditsTab;
        Dispatcher.UIThread.RunJobs();

        var first = window.CreditsPage.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible);
        Assert.Equal($"Job Radar {built}", Assert.IsType<SelectableTextBlock>(first).Text);
        window.Close();
    }
}
