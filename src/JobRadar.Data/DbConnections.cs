using Microsoft.Data.Sqlite;

namespace JobRadar.Data;

/// <summary>Opens the writer and reader connections with the data design's pragmas.</summary>
public static class DbConnections
{
    private static readonly Lazy<bool> _initialized = new(
        () =>
        {
            SQLitePCL.Batteries_V2.Init();
            return true;
        },
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Opens the single writer connection: read-write, creates the file, not pooled.</summary>
    public static SqliteConnection OpenWriter(string path) =>
        Open(path, SqliteOpenMode.ReadWriteCreate, pooling: false, DbPragmas.Writer);

    /// <summary>Opens a read-only, pooled reader connection.</summary>
    public static SqliteConnection OpenReader(string path) =>
        Open(path, SqliteOpenMode.ReadOnly, pooling: true, DbPragmas.Reader);

    private static SqliteConnection Open(
        string path, SqliteOpenMode mode, bool pooling, IReadOnlyList<(string Name, string Value)> pragmas)
    {
        _ = _initialized.Value;
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = pooling,
        }.ToString();

        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            Db.ApplyPragmas(connection, pragmas);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
