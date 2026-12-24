using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JobRadar.App.ViewModels;
using JobRadar.App.Views;
using JobRadar.Data;
using JobRadar.Rating;

namespace JobRadar.App.Tests;

[Collection(typeof(KeyboardFocusTests))]
public sealed class CheckTitlesTests
{
    private static readonly string[] _postings =
        ["Registered Nurse", "Senior Registered Nurse - Nights", "Registered Nurse Educator", "ICU Nurse", "ICU Nurse - Nights", "Charge Nurse", "Nurse Practitioner", "Baker"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task TheKeyboardChecksTitlesAndAddsSuggestionsAfterWhatIsTyped()
    {
        await using var hosted = await Show(null, _postings);
        var (window, page) = (hosted.Window, hosted.Window.ProfilePage);

        page.TitlesBox.Focus();
        window.KeyTextInput("Registered Nurse");
        hosted.Press(PhysicalKey.Enter);
        window.KeyTextInput("ICU Ninja");
        hosted.Press(PhysicalKey.Tab);
        Assert.True(page.CheckButton.IsFocused);
        hosted.Press(PhysicalKey.Space);
        await HostedWindow.Until(() => page.CheckText.Text == "Checked 2 titles against 8 postings. 4 suggestions.");

        // Nothing was saved, and the button keeps focus.
        Assert.Equal((true, null), (page.CheckButton.IsFocused, hosted.Host.Settings?.Get(SettingStore.ProfileKey)));
        Assert.Equal(["Registered Nurse: fits 2 postings, related to 1", "ICU Ninja: no postings yet"], Texts(page.CountList));
        Assert.Equal(("Also in your postings:", true), (page.SuggestionLabel.Text, page.SuggestionBox.IsVisible));
        Assert.Equal(["ICU Nurse (2)", "Charge Nurse (1)", "Registered Nurse Educator (1)", "Nurse Practitioner (1)"], Texts(page.SuggestionList));
        Assert.Equal(["Add ICU Nurse, 2 postings", "Add Charge Nurse, 1 posting", "Add Registered Nurse Educator, 1 posting", "Add Nurse Practitioner, 1 posting"], Buttons(page).Select(AutomationProperties.GetName));

        // Each added title gets its own line. Focus goes to the button that takes its place, and to the box after the last.
        hosted.Press(PhysicalKey.Tab);
        hosted.Press(PhysicalKey.Tab);
        Assert.True(Buttons(page)[1].IsFocused);
        hosted.Press(PhysicalKey.Space);
        await HostedWindow.Until(() => Buttons(page) is [_, { IsFocused: true }, _]);
        Assert.Equal(["ICU Nurse (2)", "Registered Nurse Educator (1)", "Nurse Practitioner (1)"], Texts(page.SuggestionList));
        hosted.Press(PhysicalKey.Space);
        await HostedWindow.Until(() => Buttons(page) is [_, { IsFocused: true }]);
        hosted.Press(PhysicalKey.Space);
        await HostedWindow.Until(() => page.TitlesBox.IsFocused);
        Buttons(page)[0].Focus();
        hosted.Press(PhysicalKey.Space);
        await HostedWindow.Until(() => page.TitlesBox.IsFocused);
        Assert.Equal(Lines("Registered Nurse", "ICU Ninja", "Charge Nurse", "Registered Nurse Educator", "Nurse Practitioner", "ICU Nurse"), page.TitlesBox.Text);
        Assert.Equal((false, 2), (page.SuggestionBox.IsVisible, page.CountList.ItemCount));
    }

    [AvaloniaFact]
    public async Task OnlyTheSummaryIsAnnounced()
    {
        await using var hosted = await Show(null, _postings);
        var page = hosted.Window.ProfilePage;
        await Check(hosted, "Registered Nurse");

        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(page.CheckText));
        Assert.All(
            page.CountList.GetVisualDescendants().Concat(page.SuggestionBox.GetVisualDescendants()).Append(page.FullText).OfType<Control>(),
            control => Assert.Equal(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(control)));
    }

    [AvaloniaFact]
    public async Task WithoutTitlesOrPostingsItSaysWhatToDoFirst()
    {
        await using var hosted = await Show(null);
        var page = hosted.Window.ProfilePage;

        await Check(hosted, " \n");
        Assert.Equal("Type a job title first.", page.CheckText.Text);
        await Check(hosted, "Nurse");
        Assert.Equal(("There are no postings yet. Add a board in Sources first.", 0, false), (page.CheckText.Text, page.CountList.ItemCount, page.SuggestionBox.IsVisible));
    }

    [AvaloniaFact]
    public async Task TheTitlesToAvoidAndLevelsCountAsTyped()
    {
        await using var hosted = await Show(null, "Charge Nurse", "Senior ICU Nurse", "Junior Clinic Nurse");
        var model = Model(hosted);
        (model.AvoidTitles, model.LevelFrom) = ("charge", 3);

        await Check(hosted, "Registered Nurse");
        Assert.Equal(["ICU Nurse"], model.Suggestions.Select(s => s.Title));

        // They change what's suggested, so changing them takes the result away too.
        model.LevelFrom = 0;
        Assert.Equal(("", 0, 0), (model.CheckSummary, model.TitleCounts.Count, model.Suggestions.Count));
    }

    [AvaloniaFact]
    public async Task TypingClearsTheResultButSavingKeepsIt()
    {
        await using var hosted = await Show(null, _postings);
        var (window, page) = (hosted.Window, hosted.Window.ProfilePage);
        await Check(hosted, "Registered Nurse\n\n");
        await Model(hosted).SaveCommand.ExecuteAsync(null);
        Assert.Equal(("Registered Nurse", 4), (page.TitlesBox.Text, page.SuggestionList.ItemCount));

        page.TitlesBox.Focus();
        window.KeyTextInput("x");
        Assert.Equal((false, 0, false), (page.CheckText.IsVisible, page.CountList.ItemCount, page.SuggestionBox.IsVisible));
    }

    [AvaloniaFact]
    public async Task SuggestionsStopAtTwentyTitles()
    {
        await using var hosted = await Show(null, _postings);
        var (model, page) = (Model(hosted), hosted.Window.ProfilePage);
        await Check(hosted, Lines([.. Enumerable.Range(1, 19).Select(i => $"Nurse Kind{i}")]));
        Assert.Equal((true, false), (model.Suggestions.Count > 1, page.FullText.IsVisible));

        model.Suggestions[0].Add.Execute(null);
        Assert.Equal((20, 0, "20 titles is the most a profile can have."), (page.TitlesBox.Text?.Split('\n').Length, model.Suggestions.Count, page.FullText.Text));
        await model.CheckTitlesCommand.ExecuteAsync(null);
        Assert.Equal((20, 0, true), (model.TitleCounts.Count, model.Suggestions.Count, page.FullText.IsVisible));
    }

    [AvaloniaFact]
    public async Task APostingThatArrivesDuringACheckCountsInTheNext()
    {
        using var gate = new ManualResetEventSlim();
        IReadOnlyList<PostingTitle>? read = null;
        AppHost? host = null;
        await using var hosted = await Show(
            data => data with
            {
                Check = profile =>
                {
                    read = host?.Views?.ListTitles() ?? [];
                    gate.Wait(Ct);
                    return TitleCheck.Run(profile, read);
                },
            },
            "Registered Nurse");
        host = hosted.Host;
        var model = Model(hosted);

        var checking = Check(hosted, "Registered Nurse");
        await HostedWindow.Until(() => read is not null);
        await (host.Postings?.IngestAsync(1, [Posting(9, "Registered Nurse", hosted.Time.GetUtcNow())], false, hosted.Time.GetUtcNow(), cancellationToken: Ct) ?? Task.CompletedTask);
        hosted.Model.OnPostingsChanged([]);

        // A second press meanwhile does nothing.
        await model.CheckTitlesCommand.ExecuteAsync(null);
        Assert.Equal("", model.CheckSummary);
        gate.Set();
        await checking;
        Assert.Equal("Registered Nurse: fits 1 posting", Assert.Single(model.TitleCounts));
        await model.CheckTitlesCommand.ExecuteAsync(null);
        Assert.Equal("Registered Nurse: fits 2 postings", Assert.Single(model.TitleCounts));
    }

    [AvaloniaFact]
    public async Task ACheckThatEndsAfterAnEditShowsNothingAndAFailedOneSaysSo()
    {
        using var gate = new ManualResetEventSlim();
        await using var hosted = await Show(data => data with { Check = profile => gate.Wait(TimeSpan.FromSeconds(10), Ct) && profile.Titles?.Count > 1 ? throw new InvalidOperationException("No.") : data.Check(profile) }, _postings);
        var model = Model(hosted);

        var checking = Check(hosted, "Registered Nurse");
        model.Titles = "Baker";
        gate.Set();
        await checking;
        Assert.Equal(("", 0), (model.CheckSummary, model.TitleCounts.Count));

        await Check(hosted, "Baker\nNurse");
        Assert.Equal(("Couldn't check your titles. Try again.", "Baker\nNurse"), (model.CheckSummary, model.Titles));
    }

    [AvaloniaTheory]
    [InlineData(900, 600)]
    // The same window at 200% scaling.
    [InlineData(450, 300)]
    public async Task TheResultFits(double width, double height)
    {
        await using var hosted = await Show(null, [.. Enumerable.Range('A', 8).Select(letter => $"{new string((char)letter, 12)} Community Health and Home Care Visiting Registered Night Nurse")]);
        var (window, page) = (hosted.Window, hosted.Window.ProfilePage);
        (window.Width, window.Height) = (width, height);
        await Check(hosted, "Clinic Nurse");

        Assert.Equal((8, true), (page.SuggestionList.ItemCount, page.Scroller.Extent.Width <= page.Scroller.Viewport.Width));
        Assert.All(Buttons(page), button =>
        {
            button.Focus();
            button.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            var at = button.TranslatePoint(default, page.Scroller) ?? new Point(-1, -1);
            Assert.True(at is { X: >= 0, Y: >= 0 } && at.X + button.Bounds.Width <= page.Scroller.Viewport.Width && at.Y + button.Bounds.Height <= page.Scroller.Viewport.Height + 0.5, $"{at}");
        });
    }

    private static ProfileViewModel Model(HostedWindow hosted) => hosted.Model.Profile ?? throw new InvalidOperationException("Not shown.");

    private static async Task Check(HostedWindow hosted, string titles)
    {
        Model(hosted).Titles = titles;
        await Model(hosted).CheckTitlesCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
    }

    private static List<Button> Buttons(ProfileView page) => [.. page.SuggestionList.GetVisualDescendants().OfType<Button>()];

    private static IEnumerable<string?> Texts(ItemsControl list) => list.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text);

    private static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines);

    private static IncomingPosting Posting(int job, string title, DateTimeOffset at)
    {
        var posting = HostedWindow.Posting(job, at);
        return posting with { Title = title, Fields = posting.Fields is { } fields ? fields with { TitleClean = title } : null };
    }

    // A window on the Profile tab with one posting for each title.
    private static async Task<HostedWindow> Show(Func<ProfileData, ProfileData>? profile, params string[] titles)
    {
        var hosted = await HostedWindow.StartAsync(
            async (sources, postings, now) =>
            {
                var board = await sources.AddSourceAsync("greenhouse", "example-co", null);
                await sources.SetStatusAsync(board, SourceStatus.Disabled);
                await postings.IngestAsync(board, [.. titles.Select((title, i) => Posting(i + 1, title, now))], false, now);
            },
            profile: profile);
        hosted.Window.Tabs.SelectedItem = hosted.Window.ProfileTab;
        Dispatcher.UIThread.RunJobs();
        return hosted;
    }
}
