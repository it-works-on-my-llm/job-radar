using System.Globalization;
using Microsoft.Data.Sqlite;

namespace JobRadar.Data;

/// <summary>
/// Runs SQL built by <see cref="SqlHandler"/>. This is the only file that sets
/// <c>SqliteCommand.CommandText</c>; the banned-API analyzer stops any other code under src/.
/// </summary>
public static class Db
{
    /// <summary>Runs a statement and returns the number of rows it changed.</summary>
    public static int Execute(SqliteConnection connection, ref SqlHandler sql)
    {
        using var command = Create(connection, sql.ToSql());
        return command.ExecuteNonQuery();
    }

    /// <summary>Returns the first column of the first row as a long, or null for NULL or no rows.</summary>
    public static long? ScalarInt64(SqliteConnection connection, ref SqlHandler sql)
    {
        using var command = Create(connection, sql.ToSql());
        return command.ExecuteScalar() is { } value and not DBNull
            ? Convert.ToInt64(value, CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary>Returns the first column of the first row as a string, or null for NULL or no rows.</summary>
    public static string? ScalarString(SqliteConnection connection, ref SqlHandler sql)
    {
        using var command = Create(connection, sql.ToSql());
        return command.ExecuteScalar() is { } value and not DBNull
            ? Convert.ToString(value, CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary>Runs a query and maps every row with a hand-written mapper.</summary>
    public static List<T> Query<T>(SqliteConnection connection, ref SqlHandler sql, Func<SqliteDataReader, T> map)
    {
        using var command = Create(connection, sql.ToSql());
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    /// <summary>
    /// Runs the action inside BEGIN IMMEDIATE ... COMMIT. If it throws, rolls back and rethrows.
    /// </summary>
    public static void ImmediateTransaction(SqliteConnection connection, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Execute(connection, $"BEGIN IMMEDIATE;");
        try
        {
            action();
            Execute(connection, $"COMMIT;");
        }
        catch
        {
            // SQLite may already have rolled back (for example after SQLITE_FULL); only roll back
            // if the transaction is still open, so the original exception is the one rethrown.
            if (SQLitePCL.raw.sqlite3_get_autocommit(connection.Handle) == 0)
            {
                Execute(connection, $"ROLLBACK;");
            }

            throw;
        }
    }

    /// <summary>Applies a pragma set from <see cref="DbPragmas"/>, the only source of pragma text.</summary>
    internal static void ApplyPragmas(SqliteConnection connection, IReadOnlyList<(string Name, string Value)> pragmas)
    {
        foreach (var (name, value) in pragmas)
        {
            using var command = Create(connection, new Sql($"PRAGMA {name} = {value};", []));
            command.ExecuteNonQuery();
        }
    }

    private static SqliteCommand Create(SqliteConnection connection, Sql sql)
    {
        var command = connection.CreateCommand();
        try
        {
            // The one place CommandText is set: the text comes from SqlHandler literals or DbPragmas
            // constants, and every value is added below as a parameter.
#pragma warning disable RS0030
            command.CommandText = sql.Text;
#pragma warning restore RS0030
            for (var i = 0; i < sql.Values.Count; i++)
            {
                command.Parameters.AddWithValue(Sql.ParameterName(i), sql.Values[i]);
            }

            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }
}
