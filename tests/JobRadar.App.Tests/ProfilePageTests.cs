using System.Globalization;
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
public sealed class ProfilePageTests : IDisposable
{
    // Every posting scores 100 unless the profile excludes its title.
    private const string Rules = """
        { "schemaVersion": 1, "name": "Profile", "threshold": 60, "concepts": [],
          "knockouts": [{ "type": "titleMatch", "id": "title", "atLeast": "partial", "reason": "r" }],
          "factors": [{ "type": "titleMatch", "id": "fit", "maxPoints": 100, "value": { "fn": "table", "values": { "none": 0 }, "default": 1 }, "missing": { "policy": "neutral" } }] }
        """;

    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public ProfilePageTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => CultureInfo.CurrentCulture = _culture;

    [AvaloniaFact]
    public async Task AnEmptyProfileShowsEmptyFieldsWithNamesAndHelpInOrder()
    {
        await using var hosted = await Show();
        var page = hosted.Window.ProfilePage;

        Assert.Equal((1, "Profile"), (hosted.Window.Tabs.SelectedIndex, hosted.Window.ProfileTab.Header));
        Assert.Equal(("", "", "", "", "USD"), (page.TitlesBox.Text, page.AvoidBox.Text, page.PlacesBox.Text, page.AmountBox.Text, page.CurrencyBox.Text));
        Assert.Equal((0, 0, 0, "Any", 9), (page.FromChoice.SelectedIndex, page.ToChoice.SelectedIndex, page.PeriodChoice.SelectedIndex, page.FromChoice.SelectedItem, page.ToChoice.ItemCount));
        Assert.Equal((false, false, false), (page.RemoteBox.IsChecked, page.HybridBox.IsChecked, page.OnSiteBox.IsChecked));

        Control[] order =
        [
            page.TitlesBox, page.CheckButton, page.AvoidBox, page.FromChoice, page.ToChoice, page.RemoteBox, page.HybridBox, page.OnSiteBox, page.PlacesBox, page.AmountBox,
            page.CurrencyBox, page.PeriodChoice, page.SaveButton, page.DiscardButton,
        ];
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
        hosted.Press(PhysicalKey.Tab);
        window.KeyTextInput("sales");
        hosted.Press(PhysicalKey.Tab);
        hosted.Press(PhysicalKey.ArrowDown);
        hosted.Press(PhysicalKey.ArrowDown);
        hosted.Press(PhysicalKey.Tab);
        hosted.Press(PhysicalKey.ArrowDown);
        hosted.Press(PhysicalKey.ArrowDown);
        hosted.Press(PhysicalKey.ArrowDown);
        hosted.Press(PhysicalKey.ArrowDown);
        hosted.Press(PhysicalKey.Tab);
        hosted.Press(PhysicalKey.Space);
        hosted.Press(PhysicalKey.Tab);
        hosted.Press(PhysicalKey.Tab);
        hosted.Press(PhysicalKey.Space);
        hosted.Press(PhysicalKey.Tab);
        window.KeyTextInput("Columbus, OH");
        hosted.Press(PhysicalKey.Tab);
        window.KeyTextInput("60,000");
        hosted.Press(PhysicalKey.Tab);
        page.CurrencyBox.SelectAll();
        window.KeyTextInput("cad");
        hosted.Press(PhysicalKey.Tab);
        hosted.Press(PhysicalKey.ArrowDown);
        hosted.Press(PhysicalKey.Tab);
        Assert.True(page.SaveButton.IsFocused);
        hosted.Press(PhysicalKey.Space);
        await HostedWindow.Until(() => page.MessageText.Text == "Saved. 2 of 2 postings are Curated." && page.SaveButton.IsFocused);

        var expected = new ProfileDocument(
            1, ["Widget Engineer", "Gadget Engineer"], ["sales"], new("junior", "senior"), ["remote", "onsite"], ["Columbus, OH"], new(60000, "CAD", "month"));
        Assert.Equal(Profile.Encode(expected), hosted.Host.Settings?.Get(SettingStore.ProfileKey));

        // A page opened later shows the same.
        var again = new ProfileViewModel(ProfileData.From(hosted.Host));
        await again.LoadAsync();
        Assert.Equal((page.TitlesBox.Text, "sales", 2, 4), (again.Titles, again.AvoidTitles, again.LevelFrom, again.LevelTo));
        Assert.Equal((true, false, true, "Columbus, OH"), (again.Remote, again.Hybrid, again.OnSite, again.Places));
        Assert.Equal(("60,000", "CAD", 1, page.TitlesBox.Text), (again.PayAmount, again.PayCurrency, again.PayPeriod, $"Widget Engineer{Environment.NewLine}Gadget Engineer"));
    }

    [AvaloniaFact]
    public async Task SavingSaysHowManyPostingsAreCuratedNow()
    {
        await using var hosted = await Show(1, 2);
        var model = Model(hosted);

        model.Titles = "Baker";
        await model.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Saved. 0 of 2 postings are Curated. Try more titles or fewer limits.", model.Message);
        await HostedWindow.Until(() => hosted.Model.Current?.Rows.All(row => row.Excluded) == true);

        // An edit takes the result away, and saving the same again changes nothing.
        model.Titles += "\n\n";
        Assert.Equal("", model.Message);
        await model.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Nothing changed.", model.Message);

        await (hosted.Host.Postings?.SetDismissedAsync(HostedWindow.Posting(2, default).SeenKey, true, Ct) ?? Task.CompletedTask);
        model.Titles = "Widget Engineer";
        await model.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Saved. 1 of 1 posting is Curated.", model.Message);
    }

    [AvaloniaFact]
    public async Task WithoutPostingsThereIsNothingToCount()
    {
        await using var hosted = await Show();
        var model = Model(hosted);
        model.Remote = true;

        await model.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Saved. There are no postings to score yet.", model.Message);
    }

    [AvaloniaFact]
    public async Task ProblemsShowInWordsAndStayWhileTheyAreFixed()
    {
        await using var hosted = await Show(1);
        var page = hosted.Window.ProfilePage;
        const string Typed = "Nurse\n\nnurse";
        (page.TitlesBox.Text, page.AmountBox.Text) = (Typed, "lots");

        page.AmountBox.Focus();
        hosted.Press(PhysicalKey.Enter);
        await HostedWindow.Until(() => page.MessageText.Text == "Not saved. Fix these 2 problems:");
        Assert.Equal(
            ["Job titles, line 3: \"nurse\" is listed twice.", "Least pay: enter a number above 0, such as 60,000, or leave it empty."],
            page.ProblemList.GetVisualDescendants().OfType<SelectableTextBlock>().Select(t => t.Text));
        Assert.Equal((Typed, "lots", null), (page.TitlesBox.Text, page.AmountBox.Text, hosted.Host.Settings?.Get(SettingStore.ProfileKey)));

        page.AmountBox.Text = "";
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
        await HostedWindow.Until(() => window.StatusText.Text == "Ready" && page.MessageText.Text == "Saved. 1 of 1 posting is Curated.");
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
        Assert.Equal((true, false, false, false), (page.TitlesBox.IsReadOnly, page.FromChoice.IsEffectivelyEnabled, page.RemoteBox.IsEffectivelyEnabled, page.PeriodChoice.IsEffectivelyEnabled));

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

    [AvaloniaFact]
    public async Task AmountsAreShownAndReadWithCommaDecimals()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        await using var hosted = await Show();
        var page = hosted.Window.ProfilePage;
        Assert.Equal("EUR", page.CurrencyBox.Text);
        page.AmountBox.Focus();
        hosted.Window.KeyTextInput("1.021,50");
        hosted.Press(PhysicalKey.Enter);
        await HostedWindow.Until(() => page.MessageText.Text?.StartsWith("Saved.", StringComparison.Ordinal) == true);

        Assert.Equal((1021.5m, "1.021,5"), (hosted.Host.CurrentProfile.Pay?.Minimum, page.AmountBox.Text));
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
        foreach (var control in new Control[] { page.TitlesBox, page.ToChoice, page.OnSiteBox, page.PlacesBox, page.PeriodChoice, page.DiscardButton })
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
