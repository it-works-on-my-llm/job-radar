using Avalonia;
using JobRadar.Data;

namespace JobRadar.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (!args.Contains(SmokeRun.Argument, StringComparer.Ordinal))
        {
            // Held until the app exits, so a second copy can't open the database with a second writer.
            using var instance = InstanceLock.TryAcquire(AppPaths.RuntimeDirectory());
            return BuildAvaloniaApp(instance).StartWithClassicDesktopLifetime(args);
        }

        SmokeRun.StartWatchdog();

        // The smoke run locks a new temporary folder, never the user's folders.
        var folder = Directory.CreateTempSubdirectory("jobradar-smoke-");
        try
        {
            using var instance = InstanceLock.TryAcquire(folder.FullName);
            SmokeRun.LockDirectory = folder.FullName;
            return BuildAvaloniaApp(instance).StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    public static AppBuilder BuildAvaloniaApp() => Configure(() => new App());

    // A null lock means another copy holds it, so only the already-running notice is shown.
    private static AppBuilder BuildAvaloniaApp(InstanceLock? instance) =>
        Configure(() => new App { Instance = instance, AlreadyRunning = instance is null });

    private static AppBuilder Configure(Func<App> create) =>
        AppBuilder.Configure(create)
            .UsePlatformDetect()
            .LogToTrace();
}
