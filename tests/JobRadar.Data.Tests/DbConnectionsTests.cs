using Microsoft.Data.Sqlite;

namespace JobRadar.Data.Tests;

// PRAGMA names can't be bound parameters, so every read below is a literal statement.
public sealed class DbConnectionsTests : IDisposable
{
    private readonly TempDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Fact]
    public void WriterPragmasMatchTheDataDesign()
    {
        using var c = DbConnections.OpenWriter(_database.Path);

        Assert.Equal("4096", Db.ScalarString(c, $"PRAGMA page_size;"));
        Assert.Equal("2", Db.ScalarString(c, $"PRAGMA auto_vacuum;")); // INCREMENTAL
        Assert.Equal("-16384", Db.ScalarString(c, $"PRAGMA cache_size;"));
        AssertSharedPragmas(c);
    }

    [Fact]
    public void ReaderPragmasMatchTheDataDesign()
    {
        using var writer = DbConnections.OpenWriter(_database.Path);
        using var c = DbConnections.OpenReader(_database.Path);

        Assert.Equal("-4096", Db.ScalarString(c, $"PRAGMA cache_size;"));
        AssertSharedPragmas(c);
    }

    [Fact]
    public void ReaderCannotWrite()
    {
        using var writer = DbConnections.OpenWriter(_database.Path);
        Db.Execute(writer, $"CREATE TABLE t (i INTEGER);");
        using var reader = DbConnections.OpenReader(_database.Path);

        var error = Assert.Throws<SqliteException>(() => Db.Execute(reader, $"INSERT INTO t VALUES ({1});"));

        Assert.Equal(8, error.SqliteErrorCode); // SQLITE_READONLY
        Assert.Equal(0, Db.ScalarInt64(writer, $"SELECT count(*) FROM t;"));
    }

    private static void AssertSharedPragmas(SqliteConnection c)
    {
        Assert.Equal("5000", Db.ScalarString(c, $"PRAGMA busy_timeout;"));
        Assert.Equal("wal", Db.ScalarString(c, $"PRAGMA journal_mode;"));
        Assert.Equal("1", Db.ScalarString(c, $"PRAGMA synchronous;")); // NORMAL
        Assert.Equal("1", Db.ScalarString(c, $"PRAGMA foreign_keys;"));
        Assert.Equal("2", Db.ScalarString(c, $"PRAGMA temp_store;")); // MEMORY
        Assert.Equal("0", Db.ScalarString(c, $"PRAGMA trusted_schema;"));
        Assert.Equal("33554432", Db.ScalarString(c, $"PRAGMA journal_size_limit;"));
    }
}
