using Avalonia.Automation;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using JobRadar.Data;

namespace JobRadar.App.Tests;

[Collection(typeof(KeyboardFocusTests))]
public sealed class ProfileNoticeTests
{
    private const string Nurse = """{"schemaVersion":1,"titles":["Nurse"]}""";
    private const string Unread = "Your saved profile couldn't be read, so nothing is set. Saving here replaces it.";
    private const string NoProfile = """
        { "schemaVersion": 1, "name": "Age", "threshold": 60, "concepts": [], "knockouts": [],
          "factors": [{ "type": "age", "id": "fresh", "maxPoints": 100, "value": { "fn": "decay", "shape": "exp", "origin": 0, "offset": 0, "scale": 24, "decay": 0.5 }, "missing": { "policy": "neutral" } }] }
        """;

    private const string AvoidOnly = """{ "type": "avoidTitles", "id": "avoid", "reason": "r" }""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [AvaloniaTheory]
    [InlineData("{ not json", Unread)]
    [InlineData("""{ "schemaVersion": 1, "titles": [""] }""", Unread)]
    [InlineData("""{ "schemaVersion": 2, "titles": ["Nurse"] }""", Unread + " It was saved by a newer version of Job Radar.")]
    public async Task AProfileThatCouldNotBeReadSaysSoUntilOneIsSaved(string stored, string notice)
    {
        await using var hosted = await HostedWindow.StartAsync(storedProfile: stored);
        var (window, page) = (hosted.Window, hosted.Window.ProfilePage);
        window.Tabs.SelectedItem = window.ProfileTab;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((true, notice, "", stored), (page.UnreadBox.IsVisible, page.UnreadText.Text, page.TitlesBox.Text, hosted.Host.Settings?.Get(SettingStore.ProfileKey)));

        page.TitlesBox.Text = "Nurse";
        page.SaveButton.Command?.Execute(null);
        await HostedWindow.Until(() => page.MessageText.Text?.StartsWith("Saved.", StringComparison.Ordinal) == true);

        Assert.Equal((false, Nurse), (page.UnreadBox.IsVisible, hosted.Host.Settings?.Get(SettingStore.ProfileKey)));
    }

    [AvaloniaFact]
    public async Task RulesThatDontUseTheProfileSaySoUntilSomeDo()
    {
        await using var hosted = await HostedWindow.StartAsync(storedProfile: Nurse);
        var (window, page) = (hosted.Window, hosted.Window.ProfilePage);
        await hosted.Host.SaveRulesAsync(NoProfile, Ct);
        window.Tabs.SelectedItem = window.ProfileTab;
        page.PlacesBox.Text = "Ohio";
        await HostedWindow.Until(() => page.UnusedBox.IsVisible);
        Assert.Equal("Your rules don't use this page. To use it, open Settings, press Load starter rules, then Save rules.", page.UnusedText.Text);

        // One knock-out is enough, and what's typed stays.
        await hosted.Host.SaveRulesAsync(NoProfile.Replace("\"knockouts\": []", $"\"knockouts\": [{AvoidOnly}]", StringComparison.Ordinal), Ct);
        await HostedWindow.Until(() => !page.UnusedBox.IsVisible);
        Assert.Equal(("Nurse", "Ohio"), (page.TitlesBox.Text, page.PlacesBox.Text));
    }

    [AvaloniaFact]
    public async Task TheCardOpensTheProfileAndGoesAwayOnceOneIsSaved()
    {
        await using var hosted = await HostedWindow.StartAsync(HostedWindow.WithPostings(1));
        var (window, page) = (hosted.Window, hosted.Window.ProfilePage);
        Assert.Equal((true, "Tell Job Radar what you're looking for, so Curated shows jobs that fit you."), (window.ProfileCard.IsVisible, window.ProfileCardText.Text));

        // Nothing is announced at start.
        Assert.Equal(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(window.ProfileCardText));

        window.SetUpProfileButton.Focus();
        hosted.Press(PhysicalKey.Space);
        await HostedWindow.Until(() => page.TitlesBox.IsFocused);
        Assert.Same(window.ProfileTab, window.Tabs.SelectedItem);

        page.TitlesBox.Text = "Nurse";
        page.SaveButton.Command?.Execute(null);
        await HostedWindow.Until(() => !window.ProfileCard.IsVisible);

        // Emptying the profile brings it back.
        page.TitlesBox.Text = "";
        page.SaveButton.Command?.Execute(null);
        await HostedWindow.Until(() => window.ProfileCard.IsVisible);
    }

    [AvaloniaFact]
    public async Task ASavedProfileHasNoCard()
    {
        await using var hosted = await HostedWindow.StartAsync(storedProfile: Nurse);
        Assert.Equal((false, "Nurse"), (hosted.Window.ProfileCard.IsVisible, hosted.Window.ProfilePage.TitlesBox.Text ?? hosted.Model.Profile?.Titles));
    }

    [AvaloniaFact]
    public async Task NotNowHidesTheCardForThisRun()
    {
        await using var hosted = await HostedWindow.StartAsync(HostedWindow.WithPostings(1));
        var window = hosted.Window;

        window.NotNowButton.Focus();
        hosted.Press(PhysicalKey.Space);
        Assert.Equal((false, true), (window.ProfileCard.IsVisible, window.PostingsTab.IsFocused));

        await hosted.Host.SetThresholdAsync(30, Ct);
        await HostedWindow.Until(() => hosted.Model.Current?.Rows.Count == 1);
        Assert.False(window.ProfileCard.IsVisible);
        Assert.Null(hosted.Host.Settings?.Get(SettingStore.ProfileKey));

        // The next start is another window model, which asks again.
        var next = new ViewModels.MainWindowViewModel(hosted.Time);
        await next.ShowAsync(ViewModels.PostingData.From(hosted.Host.Views ?? throw new InvalidOperationException(), hosted.Host.Postings ?? throw new InvalidOperationException(), hosted.Host.Scores ?? throw new InvalidOperationException()), profile: ViewModels.ProfileData.From(hosted.Host));
        Assert.True(next.ShowsProfileCard);
    }
}
