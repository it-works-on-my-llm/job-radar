namespace JobRadar.Data;

/// <summary>
/// The app's database: the per-user file, migrated and with its writer running. <see cref="Open"/>
/// is the single entry point the app uses at startup.
/// </summary>
public sealed class Database : IAsyncDisposable
{
    private const UnixFileMode PrivateFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private Database(string path, WriterService writer)
    {
        Path = path;
        Writer = writer;
        Reader = new DatabaseReader(path);
    }

    public string Path { get; }

    public WriterService Writer { get; }

    public DatabaseReader Reader { get; }

    /// <summary>
    /// Creates the data folder and database with user-only permissions, migrates it (backing up an
    /// existing one first) and starts the writer. A <see cref="SchemaTooNewException"/> propagates
    /// before the writer starts.
    /// </summary>
    public static Database Open(string? dataDirectoryOverride = null, TimeProvider? time = null)
    {
        time ??= TimeProvider.System;
        var folder = AppPaths.DataDirectory(dataDirectoryOverride);
        var backups = System.IO.Path.Join(folder, "backups");
        var path = System.IO.Path.Join(folder, "jobradar.db");

        CreatePrivateFolder(folder);
        CreatePrivateFolder(backups);
        CreatePrivateFile(path);
        Migrator.Migrate(path, backups, time.GetUtcNow());
        return new Database(path, new WriterService(path, time));
    }

    public ValueTask DisposeAsync() => Writer.DisposeAsync();

    // On Windows the folders and file inherit %LOCALAPPDATA%'s ACL, which only gives the user
    // (plus SYSTEM and Administrators) access, so no extra permissions are set there.
    private static void CreatePrivateFolder(string folder)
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
    /// Creates an empty database file as 0600 before SQLite opens it (SQLite gives the -wal and
    /// -shm files the same mode), or tightens an existing one. An empty file is a new database.
    /// </summary>
    private static void CreatePrivateFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        if (File.Exists(path))
        {
            File.SetUnixFileMode(path, PrivateFile);
            return;
        }

        using var _ = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = PrivateFile,
        });
    }
}
