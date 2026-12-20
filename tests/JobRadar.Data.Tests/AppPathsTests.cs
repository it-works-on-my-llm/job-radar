namespace JobRadar.Data.Tests;

public sealed class AppPathsTests
{
    private const string Home = "/home/zoë q";

    private const string DataFolder = "/data/jobradar";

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

    [Fact]
    public void LinuxRuntimeUsesAnAbsoluteXdgRuntimeDir() =>
        Assert.Equal(
            Path.Join("/run/user/1000", "jobradar"),
            AppPaths.ResolveRuntimeDirectory(OsKind.Linux, Runtime("/run/user/1000"), DataFolder));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("run/user/1000")]
    public void LinuxRuntimeFallsBackToTheDataFolder(string? runtime) =>
        Assert.Equal(DataFolder, AppPaths.ResolveRuntimeDirectory(OsKind.Linux, Runtime(runtime), DataFolder));

    [Fact]
    public void WindowsAndMacOSRuntimeIsTheDataFolder()
    {
        Assert.Equal(DataFolder, AppPaths.ResolveRuntimeDirectory(OsKind.Windows, Runtime("/run/user/1000"), DataFolder));
        Assert.Equal(DataFolder, AppPaths.ResolveRuntimeDirectory(OsKind.MacOS, Runtime("/run/user/1000"), DataFolder));
    }

    [Theory]
    [InlineData(OsKind.Linux)]
    [InlineData(OsKind.Windows)]
    [InlineData(OsKind.MacOS)]
    internal void AnExplicitDataFolderHoldsItsOwnLock(OsKind os) =>
        Assert.Equal("/elsewhere/jobradar", AppPaths.ResolveRuntimeDirectory(os, Runtime("/run/user/1000"), "/elsewhere/jobradar", "/elsewhere/jobradar"));

    private static string? NoEnvironment(string name) => null;

    private static Func<string, string?> Runtime(string? value) => name => name == "XDG_RUNTIME_DIR" ? value : null;

    private static Func<string, string?> Xdg(string? value) => name => name == "XDG_DATA_HOME" ? value : null;
}
