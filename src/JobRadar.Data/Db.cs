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
        ImmediateTransaction(connection, () =>
        {
            action();
            return true;
        });
    }

    /// <summary>
    /// Runs the work inside BEGIN IMMEDIATE ... COMMIT and returns its result. If it throws,
    /// rolls back and rethrows.
    /// </summary>
    public static T ImmediateTransaction<T>(SqliteConnection connection, Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        Execute(connection, $"BEGIN IMMEDIATE;");
        try
        {
            var result = work();
            Execute(connection, $"COMMIT;");
            return result;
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

    /// <summary>Runs work inside BEGIN ... COMMIT, so every read in it sees one snapshot.</summary>
    internal static T ReadTransaction<T>(SqliteConnection connection, Func<T> work)
    {
        Execute(connection, $"BEGIN;");
        try
        {
            var result = work();
            Execute(connection, $"COMMIT;");
            return result;
        }
        catch
        {
            if (SQLitePCL.raw.sqlite3_get_autocommit(connection.Handle) == 0)
            {
                Execute(connection, $"ROLLBACK;");
            }

            throw;
        }
    }

    /// <summary>Runs one of the fixed maintenance statements from <see cref="DbPragmas"/>.</summary>
    internal static void RunMaintenance(SqliteConnection connection, MaintenancePragma pragma)
    {
        using var command = Create(connection, new Sql(DbPragmas.Statement(pragma), []));
        command.ExecuteNonQuery();
    }

    /// <summary>Runs one of the fixed maintenance statements from <see cref="DbPragmas"/> and returns its single value.</summary>
    internal static long MaintenanceScalar(SqliteConnection connection, MaintenancePragma pragma)
    {
        using var command = Create(connection, new Sql(DbPragmas.Statement(pragma), []));
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Applies the <see cref="DbPragmas"/> set for a role, the only source of pragma text.</summary>
    internal static void ApplyPragmas(SqliteConnection connection, ConnectionRole role)
    {
        var newDatabase = role == ConnectionRole.Writer && ScalarInt64(connection, $"PRAGMA page_count;") == 0;
        foreach (var (name, value) in DbPragmas.For(role, newDatabase))
        {
            ApplyPragma(connection, name, value);
        }
    }

    /// <summary>Switches synchronous to FULL for a migration, or back to the normal setting.</summary>
    internal static void SetSynchronous(SqliteConnection connection, bool full) =>
        ApplyPragma(connection, "synchronous", full ? DbPragmas.SynchronousDuringMigration : DbPragmas.Synchronous);

    /// <summary>
    /// Sets PRAGMA user_version. PRAGMA can't take a bound parameter, so the text holds the
    /// number itself, formatted invariantly from an int: it can only be digits.
    /// </summary>
    internal static void SetUserVersion(SqliteConnection connection, int version)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(version);
        ApplyPragma(connection, "user_version", version.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Runs a migration script as written: DDL can't be parameterized, and a script may hold
    /// several statements. Only the migrator creates <see cref="MigrationScript"/>, from the
    /// embedded Migrations/*.sql resources, so no runtime text reaches this path.
    /// </summary>
    internal static void ExecuteScript(SqliteConnection connection, MigrationScript script)
    {
        using var command = Create(connection, new Sql(script.Sql, []));
        command.ExecuteNonQuery();
    }

    private static void ApplyPragma(SqliteConnection connection, string name, string value)
    {
        using var command = Create(connection, new Sql($"PRAGMA {name} = {value};", []));
        command.ExecuteNonQuery();
    }

    private static SqliteCommand Create(SqliteConnection connection, Sql sql)
    {
        var command = connection.CreateCommand();
        try
        {
            // The one place CommandText is set: the text comes from SqlHandler literals, DbPragmas
            // constants, an invariant int, or an embedded migration, and every value is a parameter.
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
