namespace JobRadar.Core.Tests;

public class AppInfoTests
{
    [Fact]
    public void NameIsJobRadar() => Assert.Equal("Job Radar", AppInfo.Name);

    [Theory]
    [InlineData("0.1.0+75b87e65f3073b42a1a59ff3a2302b572594b7c6", "0.1.0")]
    [InlineData("0.1.0-dev+75b87e65f3073b42a1a59ff3a2302b572594b7c6", "0.1.0-dev")]
    [InlineData("0.1.0-dev", "0.1.0-dev")]
    [InlineData("1.2.3", "1.2.3")]
    public void TheVersionLosesItsCommitAndKeepsItsSuffix(string informational, string expected) =>
        Assert.Equal(expected, AppInfo.WithoutCommit(informational));
}
