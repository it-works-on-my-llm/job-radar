using Microsoft.Data.Sqlite;

namespace JobRadar.Data.Tests;

public sealed class DbTests : IDisposable
{
    private readonly TempDatabase _database = new();
    private readonly SqliteConnection _writer;

    public DbTests()
    {
        _writer = DbConnections.OpenWriter(_database.Path);
        Db.Execute(_writer, $"CREATE TABLE t (l INTEGER, i INTEGER, b INTEGER, d REAL, s TEXT, y BLOB);");
    }

    public void Dispose()
    {
        _writer.Dispose();
        _database.Dispose();
    }

    [Fact]
    public void EverySupportedTypeRoundTrips()
    {
        byte[] blob = [0, 1, 254, 255];
        var changed = Db.Execute(_writer, $"INSERT INTO t VALUES ({9_000_000_000L}, {-42}, {true}, {2.5}, {"héllo"}, {blob});");

        var row = Db.Query(_writer, $"SELECT l, i, b, d, s, y FROM t;", r =>
            (r.GetInt64(0), r.GetInt32(1), r.GetBoolean(2), r.GetDouble(3), r.GetString(4), r.GetFieldValue<byte[]>(5)));

        Assert.Equal(1, changed);
        Assert.Equal((9_000_000_000L, -42, true, 2.5, "héllo"), (row[0].Item1, row[0].Item2, row[0].Item3, row[0].Item4, row[0].Item5));
        Assert.Equal(blob, row[0].Item6);
    }

    [Fact]
    public void NullableTypesRoundTripValuesAndNull()
    {
        long? l = 7;
        int? i = 8;
        bool? b = false;
        double? d = 0.25;
        Db.Execute(_writer, $"INSERT INTO t VALUES ({l}, {i}, {b}, {d}, {(string?)null}, {(byte[]?)null});");
        l = null;
        i = null;
        b = null;
        d = null;
        Db.Execute(_writer, $"INSERT INTO t VALUES ({l}, {i}, {b}, {d}, {(string?)null}, {(byte[]?)null});");

        var rows = Db.Query(_writer, $"SELECT l, i, b, d, s, y FROM t ORDER BY rowid;", r =>
            Enumerable.Range(0, 6).Select(c => r.IsDBNull(c) ? null : r.GetValue(c)).ToArray());

        Assert.Equal([7L, 8L, 0L, 0.25, null, null], rows[0]);
        Assert.All(rows[1], Assert.Null);
    }

    [Fact]
    public void HolesBecomeParametersNotText()
    {
        var hostile = "x'); DROP TABLE t; --";

        var sql = Build($"INSERT INTO t (s) VALUES ({hostile});");
        Db.Execute(_writer, $"INSERT INTO t (s) VALUES ({hostile});");

        Assert.Equal("INSERT INTO t (s) VALUES ($p0);", sql.Text);
        Assert.Equal(hostile, Db.ScalarString(_writer, $"SELECT s FROM t;"));
        Assert.Equal(1, Db.ScalarInt64(_writer, $"SELECT count(*) FROM sqlite_schema WHERE name = 't';"));
    }

    [Fact]
    public void ImmediateTransactionCommits()
    {
        Db.ImmediateTransaction(_writer, () => Db.Execute(_writer, $"INSERT INTO t (i) VALUES ({1});"));

        Assert.Equal(1, Db.ScalarInt64(_writer, $"SELECT count(*) FROM t;"));
    }

    [Fact]
    public void ImmediateTransactionRollsBackAndRethrows()
    {
        Db.Execute(_writer, $"INSERT INTO t (i) VALUES ({1});");

        var error = Assert.Throws<InvalidOperationException>(() => Db.ImmediateTransaction(_writer, () =>
        {
            Db.Execute(_writer, $"INSERT INTO t (i) VALUES ({2});");
            throw new InvalidOperationException("boom");
        }));

        Assert.Equal("boom", error.Message);
        Assert.Equal(1, Db.ScalarInt64(_writer, $"SELECT count(*) FROM t;"));
    }

    private static Sql Build(SqlHandler sql) => sql.ToSql();
}
