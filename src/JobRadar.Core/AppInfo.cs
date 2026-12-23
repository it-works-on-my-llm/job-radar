using System.Reflection;

namespace JobRadar.Core;

/// <summary>Basic facts about the app.</summary>
public static class AppInfo
{
    /// <summary>The app's display name.</summary>
    public const string Name = "Job Radar";

    /// <summary>Stands in for the version when the build didn't record one.</summary>
    public const string UnknownVersion = "unknown";

    /// <summary>The version this was built as, such as "0.1.0", or "0.1.0-dev" for a development build.</summary>
    public static string Version { get; } =
        WithoutCommit(typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? UnknownVersion);

    /// <summary>Drops the "+commit" part the SDK adds to an informational version; a suffix such as "-dev" stays.</summary>
    public static string WithoutCommit(string informationalVersion)
    {
        ArgumentNullException.ThrowIfNull(informationalVersion);
        return informationalVersion.Split('+')[0];
    }
}
