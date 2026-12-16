using Microsoft.Data.Sqlite;

namespace JobRadar.Data.Tests;

/// <summary>A real database file in a fresh temp folder, deleted on Dispose.</summary>
public sealed class TempDatabase : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("jobradar-data-tests-").FullName;

    public string Path => System.IO.Path.Combine(_folder, "test.db");

    public string BackupsFolder => System.IO.Path.Combine(_folder, "backups");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }
}
