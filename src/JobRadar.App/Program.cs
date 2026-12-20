using Avalonia;
using JobRadar.Data;
using Microsoft.Data.Sqlite;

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
            return Run(instance, dataDirectory: null, args);
        }

        SmokeRun.StartWatchdog();

        // The smoke run keeps its lock and its data in a new temporary folder, never the user's folders.
        var folder = Directory.CreateTempSubdirectory("jobradar-smoke-");
        try
        {
            using var instance = InstanceLock.TryAcquire(folder.FullName);
            SmokeRun.LockDirectory = folder.FullName;
            return Run(instance, folder.FullName, args);
        }
        finally
        {
            // Pooled connections keep the database open, which would stop Windows deleting it.
            SqliteConnection.ClearAllPools();
            folder.Delete(recursive: true);
        }
    }

    public static AppBuilder BuildAvaloniaApp() => Configure(() => new App());

    // With the lock, the host starts when the main window opens and shuts down once the window loop has ended; blocking
    // there holds up no UI. A null lock means another copy holds it, so only the already-running notice is shown.
    private static int Run(InstanceLock? instance, string? dataDirectory, string[] args)
    {
        var host = instance is null ? null : new AppHost();
        try
        {
            return Configure(() => new App { Instance = instance, AlreadyRunning = instance is null, Host = host, DataDirectory = dataDirectory })
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            host?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static AppBuilder Configure(Func<App> create) =>
        AppBuilder.Configure(create)
            .UsePlatformDetect()
            .LogToTrace();
}
