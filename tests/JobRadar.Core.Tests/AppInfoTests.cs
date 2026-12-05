namespace JobRadar.Core.Tests;

public class AppInfoTests
{
    [Fact]
    public void NameIsJobRadar() => Assert.Equal("Job Radar", AppInfo.Name);
}
