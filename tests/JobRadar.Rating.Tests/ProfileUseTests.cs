namespace JobRadar.Rating.Tests;

public sealed class ProfileUseTests
{
    [Fact]
    public void AnyKnockOutOrFactorThatReadsTheProfileCounts()
    {
        static bool Uses(Knockout? knockout, Factor? factor = null) =>
            RuleSet.UsesProfile(new(1, "Test", 60, [], knockout is null ? [] : [knockout], factor is null ? [] : [factor]));

        Assert.False(Uses(null));
        Assert.False(Uses(new CompanyListKnockout("k", ["Example Co"], "r"), new AgeFactor("f", 100, null, null)));
        Assert.All(
            new Knockout[] { new TitleMatchKnockout("k", null, "r"), new AvoidTitlesKnockout("k", "r"), new LevelRangeKnockout("k", 0, 0, "r"), new WorkModesKnockout("k", "r"), new PlacesKnockout("k", "r") },
            knockout => Assert.True(Uses(knockout), knockout.GetType().Name));
        Assert.All(
            new Factor[] { new TitleMatchFactor("f", 1, null, null), new LevelFitFactor("f", 1, null, null), new WantedWorkModeFactor("f", 1, null, null), new PayAgainstMinimumFactor("f", 1, null, null, null) },
            factor => Assert.True(Uses(null, factor), factor.GetType().Name));
    }

    [Fact]
    public void AProfileIsEmptyWhenNothingIsSet()
    {
        Assert.True(Profile.IsEmpty(new(1)));
        Assert.True(Profile.IsEmpty(new(1, [], [], new(null, null), [], [])));
        Assert.All(
            new ProfileDocument[] { new(1, ["Nurse"]), new(1, AvoidTitles: ["sales"]), new(1, Levels: new(null, "mid")), new(1, WorkModes: ["remote"]), new(1, Places: ["Ohio"]), new(1, Pay: new(1, "USD", "year")) },
            profile => Assert.False(Profile.IsEmpty(profile)));
    }
}
