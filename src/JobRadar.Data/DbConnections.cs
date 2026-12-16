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
        Open(path, SqliteOpenMode.ReadWriteCreate, pooling: false, ConnectionRole.Writer);

    /// <summary>Opens a read-only, pooled reader connection.</summary>
    public static SqliteConnection OpenReader(string path) =>
        Open(path, SqliteOpenMode.ReadOnly, pooling: true, ConnectionRole.Reader);

    /// <summary>
    /// Opens a backup copy read-only, unpooled and without pragmas, so it can be checked and
    /// then deleted or kept as it is.
    /// </summary>
    internal static SqliteConnection OpenCopyReadOnly(string path)
    {
        _ = _initialized.Value;
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    private static SqliteConnection Open(
        string path, SqliteOpenMode mode, bool pooling, ConnectionRole role)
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
            Db.ApplyPragmas(connection, role);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
