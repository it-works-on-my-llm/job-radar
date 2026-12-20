namespace JobRadar.Data;

/// <summary>Which data-folder convention to follow.</summary>
internal enum OsKind
{
    Windows,
    MacOS,
    Linux,
}

/// <summary>Where JobRadar keeps its data, per OS.</summary>
public static class AppPaths
{
    private const UnixFileMode PrivateFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>
    /// The data folder for this user: <paramref name="overridePath"/> if given (tests and a later
    /// --data-dir flag), otherwise the OS convention. There's deliberately no environment override.
    /// </summary>
    public static string DataDirectory(string? overridePath = null)
    {
        if (!string.IsNullOrEmpty(overridePath))
        {
            return overridePath;
        }

        var os = CurrentOs;
        var home = Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } h
            ? h
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return ResolveDataDirectory(os, Environment.GetEnvironmentVariable, home, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    }

    /// <summary>
    /// The folder for the instance lock, created with user-only permissions: <paramref name="dataDirectoryOverride"/> when
    /// given, since a different data folder is a different database; otherwise on Linux $XDG_RUNTIME_DIR/jobradar when
    /// XDG_RUNTIME_DIR is set and absolute, and the data folder everywhere else.
    /// </summary>
    public static string RuntimeDirectory(string? dataDirectoryOverride = null)
    {
        var folder = ResolveRuntimeDirectory(CurrentOs, Environment.GetEnvironmentVariable, DataDirectory(dataDirectoryOverride), dataDirectoryOverride);
        CreatePrivateFolder(folder);
        return folder;
    }

    /// <summary>The runtime-folder rule as a pure function of its inputs, so every branch can be tested on any OS.</summary>
    internal static string ResolveRuntimeDirectory(OsKind os, Func<string, string?> environment, string dataDirectory, string? dataDirectoryOverride = null) =>
        string.IsNullOrEmpty(dataDirectoryOverride) && os == OsKind.Linux && environment("XDG_RUNTIME_DIR") is { } runtime && runtime.StartsWith('/')
            ? Path.Join(runtime, "jobradar")
            : dataDirectory;

    /// <summary>Creates a folder readable only by the user, or tightens an existing one; on Windows the parent's ACL applies.</summary>
    internal static void CreatePrivateFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
        }
        else if (Directory.Exists(folder))
        {
            File.SetUnixFileMode(folder, PrivateFolder);
        }
        else
        {
            Directory.CreateDirectory(folder, PrivateFolder);
        }
    }

    /// <summary>
    /// The OS convention as a pure function of its inputs, so every branch can be tested on any OS:
    /// Windows %LOCALAPPDATA%\JobRadar; macOS ~/Library/Application Support/JobRadar from HOME;
    /// Linux $XDG_DATA_HOME/jobradar when it's set and absolute, otherwise ~/.local/share/jobradar.
    /// </summary>
    internal static string ResolveDataDirectory(OsKind os, Func<string, string?> environment, string home, string localAppData) => os switch
    {
        OsKind.Windows => Path.Join(Required(localAppData, "LocalApplicationData"), "JobRadar"),
        OsKind.MacOS => Path.Join(Required(home, "HOME"), "Library", "Application Support", "JobRadar"),

        // The XDG spec says relative values are invalid and must be ignored. A Linux absolute path
        // starts with '/', checked directly so the result doesn't depend on the OS running the test.
        OsKind.Linux => environment("XDG_DATA_HOME") is { } xdg && xdg.StartsWith('/')
            ? Path.Join(xdg, "jobradar")
            : Path.Join(Required(home, "HOME"), ".local", "share", "jobradar"),
        _ => throw new ArgumentOutOfRangeException(nameof(os), os, null),
    };

    private static OsKind CurrentOs => OperatingSystem.IsWindows() ? OsKind.Windows : OperatingSystem.IsMacOS() ? OsKind.MacOS : OsKind.Linux;

    private static string Required(string value, string name) =>
        string.IsNullOrEmpty(value) ? throw new InvalidOperationException($"Can't find the data folder: {name} is empty.") : value;
}
