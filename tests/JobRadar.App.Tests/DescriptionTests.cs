using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;
using Doc = JobRadar.Sources.RichText;

namespace JobRadar.App.Tests;

public sealed class DescriptionTests : IAsyncLifetime
{
    private PostingSeed? _seed;

    private PostingSeed Seed => _seed ?? throw new InvalidOperationException("Not initialized.");

    public async ValueTask InitializeAsync() => _seed = await PostingSeed.CreateAsync();

    public async ValueTask DisposeAsync()
    {
        if (_seed is { } seed)
        {
            await seed.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task EachBlockRendersWithItsText()
    {
        var document = Document(
            new Doc.Heading(2, [new Doc.Text("About the role")]),
            new Doc.Paragraph([new Doc.Text("We build "), new Doc.Bold([new Doc.Text("widgets")]), new Doc.Text(" with "), new Doc.Italic([new Doc.Text("care")]), new Doc.Text(".")]),
            new Doc.ListBlock(false, [Item("Rust"), Item("Go")]),
            new Doc.ListBlock(true, [Item("Apply"), Item("Interview")]),
            new Doc.Paragraph([new Doc.Text("See "), new Doc.Link(new Uri("https://example.com/jobs/42"), [new Doc.Text("the listing")])]));
        var id = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-1), description: Doc.RichDocumentCodec.Encode(document));
        var (model, window) = await Show();

        await Select(model, window, id);

        // A link is a button inside the text, which the text block counts as one object replacement character.
        var texts = Texts(window.DescriptionView);
        Assert.Equal(["About the role", "We build widgets with care.", "\u2022", "Rust", "\u2022", "Go", "1.", "Apply", "2.", "Interview", "See \ufffc"], texts);
        var paragraph = window.DescriptionView.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Inlines?.Text == "We build widgets with care.");
        Assert.Equal([typeof(Run), typeof(Bold), typeof(Run), typeof(Italic), typeof(Run)], paragraph.Inlines?.Select(i => i.GetType()) ?? []);
        var link = Assert.Single(Links(window.DescriptionView));
        Assert.Equal(("Link: the listing", "Description"), (AutomationProperties.GetName(link), AutomationProperties.GetName(window.DescriptionView)));
        Assert.True(link.IsTabStop && link.Focusable);
        Assert.False(window.DescriptionMessage.IsVisible);
    }

    [AvaloniaFact]
    public async Task ALinkShowsItsExactAddressAndOpensOnlyOnConfirm()
    {
        const string Url = "https://example.com/jobs/42?ref=radar";
        var document = Document(new Doc.Paragraph([new Doc.Link(new Uri(Url), [new Doc.Text("the listing")])]));
        var id = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-1), description: Doc.RichDocumentCodec.Encode(document));
        List<Uri> opened = [];
        var (model, window) = await Show();
        model.OpenUri = uri => { opened.Add(uri); return Task.CompletedTask; };
        await Select(model, window, id);
        var link = Assert.Single(Links(window.DescriptionView));

        link.Command?.Execute(link.CommandParameter);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((true, Url), (window.OpenConfirm.IsVisible, window.PendingUrlText.Text));
        Assert.Empty(opened);
        window.CancelOpenButton.Command?.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal((false, 0), (window.OpenConfirm.IsVisible, opened.Count));
    }

    [AvaloniaTheory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    [InlineData("mailto:jobs@example.com")]
    public void OtherLinksAreOnlyText(string href)
    {
        var view = new RichDocumentView
        {
            Document = Document(new Doc.Paragraph([new Doc.Text("Write to "), new Doc.Link(new Uri(href), [new Doc.Text("us")])])),
        };
        var window = new Window { Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(Links(view));
        Assert.Equal(["Write to us"], Texts(view));
    }

    [AvaloniaFact]
    public void ALinkUsesTheOpenCommandEvenWhenItIsBoundAfterTheDocument()
    {
        var command = new CommunityToolkit.Mvvm.Input.RelayCommand<Uri>(_ => { });
        var view = new RichDocumentView { Document = Document(new Doc.Paragraph([new Doc.Link(new Uri("https://example.com/a"), [new Doc.Text("a")])])) };
        var window = new Window { Content = view };
        window.Show();

        view.OpenLink = command;
        Dispatcher.UIThread.RunJobs();

        var link = Assert.IsType<HyperlinkButton>(Assert.Single(Links(view)));
        Assert.Equal((command, null), (link.Command, link.NavigateUri));
    }

    [AvaloniaTheory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public async Task LinksAreLegibleAndThemedInEitherTheme(string variant)
    {
        var document = Document(new Doc.Paragraph([new Doc.Link(new Uri("https://example.com/jobs/42"), [new Doc.Text("the listing")])]));
        var id = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-1), description: Doc.RichDocumentCodec.Encode(document));
        var (model, window) = await Show();
        window.RequestedThemeVariant = variant == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        await Select(model, window, id);

        var link = Assert.Single(Links(window.DescriptionView));
        var text = ThemeColors.Solid(link.Foreground);
        var background = ThemeColors.Background(window);
        var themed = ThemeColors.Solid(window.TryFindResource("HyperlinkButtonForeground", window.ActualThemeVariant, out var found) ? found : null);

        // Legible against the pane, and the theme's own link colour rather than one fixed for every variant.
        Assert.True(ThemeColors.Contrast(text, background) >= 3, $"{variant}: link {text} on {background} is {ThemeColors.Contrast(text, background):0.00}:1.");
        Assert.Equal(themed, text);
    }

    [AvaloniaFact]
    public async Task AMissingOrUndecodableDescriptionSaysSo()
    {
        var missing = await Seed.Add("Widget Engineer", Seed.Now.AddHours(-2));
        var broken = await Seed.Add("Gadget Engineer", Seed.Now.AddHours(-1), description: [1, 2, 3, 4]);
        var (model, window) = await Show();

        foreach (var id in new[] { missing, broken })
        {
            await Select(model, window, id);
            Assert.Equal((true, PostingDetailContent.NoDescription), (window.DescriptionMessage.IsVisible, window.DescriptionMessage.Text));
            Assert.Empty(window.DescriptionView.Children);
        }
    }

    [AvaloniaFact]
    public async Task TheDescriptionFollowsTheSelectionAndAFastSecondOneWins()
    {
        var slow = await Seed.Add("Slow Engineer", Seed.Now.AddHours(-2), description: Doc.RichDocumentCodec.Encode(Document(new Doc.Paragraph([new Doc.Text("Slow")]))));
        var fast = await Seed.Add("Fast Engineer", Seed.Now.AddHours(-1), description: Doc.RichDocumentCodec.Encode(Document(new Doc.Paragraph([new Doc.Text("Fast")]))));
        using var gate = new ManualResetEventSlim();
        var real = Seed.Data;
        var (model, window) = await Show(real with
        {
            ReadDetail = id => id == slow && !gate.Wait(TimeSpan.FromSeconds(5)) ? throw new TimeoutException("The gate never opened.") : real.ReadDetail(id),
        });

        window.PostingList.SelectedItem = model.Current?.Rows.Single(r => r.Id == slow);
        Dispatcher.UIThread.RunJobs();
        await Select(model, window, fast);
        gate.Set();
        for (var i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        Assert.Equal(["Fast"], Texts(window.DescriptionView));
    }

    private static Doc.RichDocument Document(params Doc.Block[] blocks) => new([.. blocks]);

    private static Doc.ListItem Item(string text) => new([new Doc.Paragraph([new Doc.Text(text)])]);

    private static List<string> Texts(Control view) =>
        [.. view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.FindAncestorOfType<Button>() is null).Select(t => t.Inlines?.Count > 0 ? t.Inlines.Text ?? "" : t.Text ?? "")];

    private static List<Button> Links(Control view) => [.. view.GetVisualDescendants().OfType<Button>()];

    private static async Task Select(MainWindowViewModel model, MainWindow window, long id)
    {
        window.PostingList.SelectedItem = model.Current?.Rows.Single(r => r.Id == id);
        for (var i = 0; i < 500 && !(model.Detail?.Content is not null && model.Detail.Row?.Id == id); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        Dispatcher.UIThread.RunJobs();
        Assert.Equal(id, model.Detail?.Row?.Id);
    }

    private async Task<(MainWindowViewModel Model, MainWindow Window)> Show(PostingData? data = null)
    {
        var model = new MainWindowViewModel(Seed.Time);
        var window = new MainWindow { DataContext = model };
        window.Show();
        await model.ShowAsync(data ?? Seed.Data);
        Dispatcher.UIThread.RunJobs();
        return (model, window);
    }
}
