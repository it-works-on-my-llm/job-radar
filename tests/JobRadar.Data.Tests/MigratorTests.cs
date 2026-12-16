using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace JobRadar.Data.Tests;

public sealed class MigratorTests : IDisposable
{
    private static readonly DateTimeOffset _t0 = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly TempDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Fact]
    public void FreshDatabaseReachesTheLatestVersionWithoutABackup()
    {
        Migrator.Migrate(_database.Path, _database.BackupsFolder, _t0);

        var latest = MigrationScript.LoadEmbedded().Count;
        using var c = DbConnections.OpenWriter(_database.Path);
        Assert.Equal(latest, Db.ScalarInt64(c, $"PRAGMA user_version;"));
        Assert.Equal(latest, Db.ScalarInt64(c, $"SELECT count(*) FROM schema_migration;"));
        Assert.Equal(1, Db.ScalarInt64(c, $"SELECT count(*) FROM sqlite_schema WHERE name = 'setting';"));
        Assert.Empty(Backups());
    }

    [Fact]
    public void UpgradeBacksUpTheOldVersionFirst()
    {
        Migrate(_t0, Table(1, "a"));
        Migrate(_t0.AddMinutes(1), Table(1, "a"), Table(2, "b"));

        var backup = Assert.Single(Backups());
        Assert.Equal("jobradar-v1-20261215T120100Z.db", Path.GetFileName(backup));
        using var copy = DbConnections.OpenCopyReadOnly(backup);
        Assert.Equal("ok", Db.ScalarString(copy, $"PRAGMA quick_check;"));
        Assert.Equal(1, Db.ScalarInt64(copy, $"SELECT count(*) FROM sqlite_schema WHERE name = 'a';"));
        Assert.Equal(0, Db.ScalarInt64(copy, $"SELECT count(*) FROM sqlite_schema WHERE name = 'b';"));
    }

    [Fact]
    public void OnlyTheNewestTwoBackupsAreKept()
    {
        Migrate(_t0, Table(1, "a"));
        Migrate(_t0.AddMinutes(1), Table(1, "a"), Table(2, "b"));
        Migrate(_t0.AddMinutes(2), Table(1, "a"), Table(2, "b"), Table(3, "c"));
        Migrate(_t0.AddMinutes(3), Table(1, "a"), Table(2, "b"), Table(3, "c"), Table(4, "d"));

        Assert.Equal(
            ["jobradar-v2-20261215T120200Z.db", "jobradar-v3-20261215T120300Z.db"],
            Backups().Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void FailingMigrationRollsBackAndKeepsEarlierOnes()
    {
        Migrate(_t0, Table(1, "a"));
        var bad = Script(2, "bad", "CREATE TABLE b (y INTEGER) STRICT; INSERT INTO missing VALUES (1);");

        Assert.Throws<SqliteException>(() => Migrate(_t0.AddMinutes(1), Table(1, "a"), bad));

        using var c = DbConnections.OpenWriter(_database.Path);
        Assert.Equal(1, Db.ScalarInt64(c, $"PRAGMA user_version;"));
        Assert.Equal(0, Db.ScalarInt64(c, $"SELECT count(*) FROM schema_migration WHERE version = 2;"));
        Assert.Equal(0, Db.ScalarInt64(c, $"SELECT count(*) FROM sqlite_schema WHERE name = 'b';"));
    }

    [Fact]
    public void NewerSchemaIsRefusedAndTheFileIsUnchanged()
    {
        Migrator.Migrate(_database.Path, _database.BackupsFolder, _t0);
        using (var c = DbConnections.OpenWriter(_database.Path))
        {
            Db.SetUserVersion(c, 99);
        }

        var before = FileHash();
        Assert.Throws<SchemaTooNewException>(() => Migrator.Migrate(_database.Path, _database.BackupsFolder, _t0));

        Assert.Equal(before, FileHash());
    }

    [Fact]
    public void EditedMigrationIsRefused()
    {
        Migrate(_t0, Table(1, "a"));

        var edited = Script(1, "table_a", "CREATE TABLE a (x INTEGER, z TEXT) STRICT;");
        var error = Assert.Throws<InvalidOperationException>(() => Migrate(_t0, edited));

        Assert.Contains("changed after it was applied", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SecondRunIsANoOp()
    {
        Migrator.Migrate(_database.Path, _database.BackupsFolder, _t0);
        var before = FileHash();

        Migrator.Migrate(_database.Path, _database.BackupsFolder, _t0.AddDays(1));

        Assert.Equal(before, FileHash());
        Assert.Empty(Backups());
    }

    [Fact]
    public void LockFileMatchesTheEmbeddedMigrations()
    {
        var locked = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "migrations.lock"));
        var embedded = MigrationScript.LoadEmbedded().Select(m => $"{m.Version:D4} {m.Name} {m.Sha256}");

        Assert.Equal(locked, embedded);
    }

    private static MigrationScript Script(int version, string name, string sql) =>
        new(version, name, Encoding.UTF8.GetBytes(sql));

    private static MigrationScript Table(int version, string table) =>
        Script(version, "table_" + table, $"CREATE TABLE {table} (x INTEGER) STRICT;");

    private void Migrate(DateTimeOffset utcNow, params MigrationScript[] migrations) =>
        new Migrator(migrations).Apply(_database.Path, _database.BackupsFolder, utcNow);

    private string[] Backups() =>
        Directory.Exists(_database.BackupsFolder) ? Directory.GetFiles(_database.BackupsFolder) : [];

    private string FileHash()
    {
        SqliteConnection.ClearAllPools();
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_database.Path)));
    }
}
