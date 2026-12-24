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
public sealed class ProfilePageTests
{
    // Every posting scores 100 unless the profile excludes its title.
    private const string Rules = """
        { "schemaVersion": 1, "name": "Profile", "threshold": 60, "concepts": [],
          "knockouts": [{ "type": "titleMatch", "id": "title", "atLeast": "partial", "reason": "r" }],
          "factors": [{ "type": "titleMatch", "id": "fit", "maxPoints": 100, "value": { "fn": "table", "values": { "none": 0 }, "default": 1 }, "missing": { "policy": "neutral" } }] }
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task AnEmptyProfileShowsEmptyFieldsWithNamesAndHelpInOrder()
    {
        await using var hosted = await Show();
        var page = hosted.Window.ProfilePage;

        Assert.Equal((1, "Profile"), (hosted.Window.Tabs.SelectedIndex, hosted.Window.ProfileTab.Header));
        Assert.Equal(("", "", ""), (page.TitlesBox.Text, page.AvoidBox.Text, page.PlacesBox.Text));

        Control[] order = [page.TitlesBox, page.AvoidBox, page.PlacesBox, page.SaveButton, page.DiscardButton];
        page.TitlesBox.Focus();
        foreach (var control in order)
        {
            Assert.True(control.IsKeyboardFocusWithin, $"{control.Name} is next.");
            Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(control) ?? (control as ContentControl)?.Content as string), control.Name);
            Assert.False(string.IsNullOrEmpty(AutomationProperties.GetHelpText(control)), control.Name);
            hosted.Press(PhysicalKey.Tab);
        }

        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(page.MessageText));
    }

    [AvaloniaFact]
    public async Task AProfileFilledInWithTheKeyboardIsSavedAndLoadsAgain()
    {
        await using var hosted = await Show(1, 2);
        var (window, page) = (hosted.Window, hosted.Window.ProfilePage);

        page.TitlesBox.Focus();
        window.KeyTextInput("Widget Engineer");
        hosted.Press(PhysicalKey.Enter);
        window.KeyTextInput("Gadget Engineer");
        hosted.Press(PhysicalKey.Tab);
        window.KeyTextInput("sales");
        hosted.Press(PhysicalKey.Tab);
        window.KeyTextInput("Columbus, OH");
        hosted.Press(PhysicalKey.Tab);
        Assert.True(page.SaveButton.IsFocused);
        hosted.Press(PhysicalKey.Space);
        await HostedWindow.Until(() => page.MessageText.Text == "Saved. Every posting was rescored." && page.SaveButton.IsFocused);

        var expected = new ProfileDocument(1, ["Widget Engineer", "Gadget Engineer"], ["sales"], Places: ["Columbus, OH"]);
        Assert.Equal(Profile.Encode(expected), hosted.Host.Settings?.Get(SettingStore.ProfileKey));

        // A page opened later shows the same.
        var again = new ProfileViewModel(ProfileData.From(hosted.Host));
        await again.LoadAsync();
        Assert.Equal(($"Widget Engineer{Environment.NewLine}Gadget Engineer", "sales", "Columbus, OH"), (again.Titles, again.AvoidTitles, again.Places));
    }

    [AvaloniaFact]
    public async Task SavingRescoresAndSavingTheSameAgainChangesNothing()
    {
        await using var hosted = await Show(1, 2);
        var model = Model(hosted);

        model.Titles = "Baker";
        await model.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Saved. Every posting was rescored.", model.Message);
        await HostedWindow.Until(() => hosted.Model.Current?.Rows.All(row => row.Excluded) == true);

        // An edit takes the result away, and saving the same again changes nothing.
        model.Titles += "\n\n";
        Assert.Equal("", model.Message);
        await model.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Nothing changed.", model.Message);
    }

    [AvaloniaFact]
    public async Task ProblemsShowInWordsAndStayWhileTheyAreFixed()
    {
        await using var hosted = await Show(1);
        var page = hosted.Window.ProfilePage;
        const string Typed = "Nurse\n\nnurse";
        (page.TitlesBox.Text, page.PlacesBox.Text) = (Typed, "Anywhere");

        page.SaveButton.Focus();
        hosted.Press(PhysicalKey.Space);
        await HostedWindow.Until(() => page.MessageText.Text == "Not saved. Fix these 2 problems:");
        Assert.Equal(
            ["Job titles, line 3: \"nurse\" is listed twice.", "Places, line 1: doesn't name a place."],
            page.ProblemList.GetVisualDescendants().OfType<SelectableTextBlock>().Select(t => t.Text));
        Assert.Equal((Typed, "Anywhere", null), (page.TitlesBox.Text, page.PlacesBox.Text, hosted.Host.Settings?.Get(SettingStore.ProfileKey)));

        page.PlacesBox.Text = "";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(("", 2), (page.MessageText.Text, page.ProblemList.ItemCount));
        page.SaveButton.Command?.Execute(null);
        await HostedWindow.Until(() => page.MessageText.Text == "Not saved. Fix this problem:");

        page.DiscardButton.Focus();
        hosted.Press(PhysicalKey.Space);
        Assert.Equal(("", "", 0, true), (page.TitlesBox.Text, page.MessageText.Text, page.ProblemList.ItemCount, page.DiscardButton.IsFocused));
    }

    [AvaloniaFact]
    public async Task AFailedSaveKeepsWhatWasTypedAndShowsInTheStatusLine()
    {
        var fail = true;
        await using var hosted = await Show(data => data with { Save = document => fail ? throw new InvalidOperationException("No.") : data.Save(document) }, 1);
        var (window, page) = (hosted.Window, hosted.Window.ProfilePage);
        (page.TitlesBox.Text, page.PlacesBox.Text) = ("Widget Engineer", "Springfield");

        page.SaveButton.Focus();
        hosted.Press(PhysicalKey.Space);
        await HostedWindow.Until(() => window.StatusText.Text == "Couldn't save that change." && page.SaveButton.IsFocused);
        Assert.Equal(("Widget Engineer", "Springfield", ""), (page.TitlesBox.Text, page.PlacesBox.Text, page.MessageText.Text));

        // What was typed also survives going to another tab and back, and the next save clears the status line.
        hosted.Press(PhysicalKey.Tab, RawInputModifiers.Control);
        Assert.Same(window.SourcesTab, window.Tabs.SelectedItem);
        hosted.Press(PhysicalKey.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal("Widget Engineer", page.TitlesBox.Text);
        fail = false;
        page.SaveButton.Command?.Execute(null);
        await HostedWindow.Until(() => window.StatusText.Text == "Ready" && page.MessageText.Text == "Saved. Every posting was rescored.");
    }

    [AvaloniaFact]
    public async Task ASaveRunsOnceAndEverythingIsOffMeanwhile()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saves = 0;
        await using var hosted = await Show(data => data with
        {
            Save = async document =>
            {
                Interlocked.Increment(ref saves);
                await gate.Task;
                return await data.Save(document) with { Rescored = false };
            },
        });
        var (page, model) = (hosted.Window.ProfilePage, Model(hosted));
        model.Titles = "Nurse";

        var saving = model.SaveCommand.ExecuteAsync(null);
        model.SaveCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(("Saving and rescoring...", false, false), (page.MessageText.Text, page.SaveButton.IsEffectivelyEnabled, page.DiscardButton.IsEffectivelyEnabled));
        Assert.Equal((true, true, true), (page.TitlesBox.IsReadOnly, page.AvoidBox.IsReadOnly, page.PlacesBox.IsReadOnly));

        gate.SetResult();
        await saving;
        Assert.Equal((1, "Saved. Postings couldn't be rescored now; the next hourly run tries again."), (Volatile.Read(ref saves), model.Message));
    }

    [AvaloniaFact]
    public async Task AProfileThatCannotBeReadSaysSoAndCannotBeSaved()
    {
        await using var hosted = await Show(data => data with { Read = () => throw new InvalidOperationException("No.") });

        Assert.Equal(("Couldn't load your profile.", false), (hosted.Window.ProfilePage.MessageText.Text, Model(hosted).SaveCommand.CanExecute(null)));
    }

    [AvaloniaTheory]
    [InlineData(900, 600)]
    // The same window at 200% scaling.
    [InlineData(450, 300)]
    public async Task EveryControlFitsAndCanBeScrolledTo(double width, double height)
    {
        await using var hosted = await Show();
        var (window, page) = (hosted.Window, hosted.Window.ProfilePage);
        (window.Width, window.Height) = (width, height);
        Dispatcher.UIThread.RunJobs();

        Assert.True(page.Scroller.Extent.Width <= page.Scroller.Viewport.Width, "Nothing is cut off at the side.");
        foreach (var control in new Control[] { page.TitlesBox, page.PlacesBox, page.DiscardButton })
        {
            control.Focus();
            control.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            var at = control.TranslatePoint(default, page.Scroller) ?? new Point(-1, -1);
            Assert.True(at is { X: >= 0, Y: >= 0 } && at.X + control.Bounds.Width <= page.Scroller.Viewport.Width && at.Y + control.Bounds.Height <= page.Scroller.Viewport.Height + 0.5, $"{control.Name} at {at}");
        }

        Assert.All(new[] { window.PostingsTab, window.CreditsTab }, tab => Assert.InRange(tab.TranslatePoint(new(tab.Bounds.Width, 0), window)?.X ?? -1, 1, width));
    }

    private static ProfileViewModel Model(HostedWindow hosted) => hosted.Model.Profile ?? throw new InvalidOperationException("Not shown.");

    private static Task<HostedWindow> Show(params int[] jobs) => Show(null, jobs);

    // A window on the Profile tab with these on-site postings for widget engineers, and rules that use the profile's titles.
    private static async Task<HostedWindow> Show(Func<ProfileData, ProfileData>? profile, params int[] jobs)
    {
        var hosted = await HostedWindow.StartAsync(HostedWindow.WithPostings(jobs), profile: profile);
        await hosted.Host.SaveRulesAsync(Rules, Ct);
        hosted.Window.Tabs.SelectedItem = hosted.Window.ProfileTab;
        Dispatcher.UIThread.RunJobs();
        return hosted;
    }
}
