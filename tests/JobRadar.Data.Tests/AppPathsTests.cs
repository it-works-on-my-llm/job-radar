namespace JobRadar.Data.Tests;

public sealed class AppPathsTests
{
    private const string Home = "/home/zoë q";

    [Fact]
    public void WindowsUsesLocalAppData() =>
        Assert.Equal(
            Path.Join(@"C:\Users\Zoë Q\AppData\Local", "JobRadar"),
            AppPaths.ResolveDataDirectory(OsKind.Windows, NoEnvironment, Home, @"C:\Users\Zoë Q\AppData\Local"));

    [Fact]
    public void MacOSUsesApplicationSupportUnderHome() =>
        Assert.Equal(
            Path.Join("/Users/zoë q", "Library", "Application Support", "JobRadar"),
            AppPaths.ResolveDataDirectory(OsKind.MacOS, NoEnvironment, "/Users/zoë q", ""));

    [Fact]
    public void LinuxUsesAnAbsoluteXdgDataHome() =>
        Assert.Equal(
            Path.Join("/data/zoë q", "jobradar"),
            AppPaths.ResolveDataDirectory(OsKind.Linux, Xdg("/data/zoë q"), Home, ""));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative/share")]
    public void LinuxFallsBackToLocalShare(string? xdg) =>
        Assert.Equal(
            Path.Join(Home, ".local", "share", "jobradar"),
            AppPaths.ResolveDataDirectory(OsKind.Linux, Xdg(xdg), Home, ""));

    [Fact]
    public void AnOverrideWins() =>
        Assert.Equal("/tmp/some dir", AppPaths.DataDirectory("/tmp/some dir"));

    private static string? NoEnvironment(string name) => null;

    private static Func<string, string?> Xdg(string? value) => name => name == "XDG_DATA_HOME" ? value : null;
}
