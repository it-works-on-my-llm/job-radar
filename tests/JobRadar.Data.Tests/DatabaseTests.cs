using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace JobRadar.Data.Tests;

public sealed class DatabaseTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("jobradar-open-tests-").FullName;

    private string DataFolder => Path.Join(_root, "data ü");

    private string DbPath => Path.Join(DataFolder, "jobradar.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task OpenCreatesMigratesWritesAndCheckpoints()
    {
        await using (var database = Database.Open(DataFolder))
        {
            Assert.Equal(DbPath, database.Path);
            Assert.True(Directory.Exists(Path.Join(DataFolder, "backups")));
            await database.Writer.WriteAsync(c => Db.Execute(c, $"INSERT INTO setting VALUES ({"k"}, {"v"}, {0});"), TestContext.Current.CancellationToken);

            Assert.Equal(MigrationScript.LoadEmbedded().Count, database.Reader.Read(c => Db.ScalarInt64(c, $"PRAGMA user_version;")));
            Assert.Equal("v", database.Reader.Read(c => Db.ScalarString(c, $"SELECT value FROM setting WHERE key = 'k';")));
        }

        var wal = new FileInfo(DbPath + "-wal");
        Assert.True(!wal.Exists || wal.Length == 0);
    }

    [Fact]
    public async Task ReopenWorksWithoutABackup()
    {
        await (await OpenAndWrite()).DisposeAsync();
        await using (Database.Open(DataFolder))
        {
        }

        Assert.Empty(Directory.GetFiles(Path.Join(DataFolder, "backups")));
    }

    [Fact]
    public async Task NewerSchemaIsRefusedAndTheFileIsUnchanged()
    {
        await (await OpenAndWrite()).DisposeAsync();
        using (var c = DbConnections.OpenWriter(DbPath))
        {
            Db.SetUserVersion(c, 99);
        }

        var before = FileHash();
        Assert.Throws<SchemaTooNewException>(() => Database.Open(DataFolder));

        Assert.Equal(before, FileHash());
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task FolderAndFilesAreUserOnly()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix modes don't apply on Windows; the data folder inherits LOCALAPPDATA's user-only ACL.");
        await using var database = await OpenAndWrite();

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(DataFolder));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(DbPath));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(DbPath + "-wal"));
    }

    private async Task<Database> OpenAndWrite()
    {
        var database = Database.Open(DataFolder);
        await database.Writer.WriteAsync(c => Db.Execute(c, $"INSERT INTO setting VALUES ({"k"}, {"v"}, {0});"), TestContext.Current.CancellationToken);
        return database;
    }

    private string FileHash()
    {
        SqliteConnection.ClearAllPools();
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(DbPath)));
    }
}
