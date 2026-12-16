using Microsoft.Data.Sqlite;

namespace JobRadar.Data;

/// <summary>
/// Runs reads on pooled read-only connections. Each call opens a connection, reads inside one
/// short BEGIN ... COMMIT transaction (a single consistent snapshot) and returns it to the pool,
/// so no reader holds a snapshot open for long.
/// </summary>
public sealed class DatabaseReader(string databasePath)
{
    public T Read<T>(Func<SqliteConnection, T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        using var connection = DbConnections.OpenReader(databasePath);
        return Db.ReadTransaction(connection, () => work(connection));
    }
}
