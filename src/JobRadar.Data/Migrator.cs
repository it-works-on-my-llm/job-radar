using System.Globalization;
using Microsoft.Data.Sqlite;

namespace JobRadar.Data;

/// <summary>
/// Brings a database up to the newest embedded migration. Each migration runs in its own
/// BEGIN IMMEDIATE transaction with synchronous=FULL and records a SHA-256 ledger row and
/// PRAGMA user_version. An existing database is backed up with VACUUM INTO first.
/// </summary>
public sealed class Migrator
{
    private const int BackupsKept = 2;
    private const string BackupPrefix = "jobradar-v";
    private const string BackupTimeFormat = "yyyyMMdd'T'HHmmss'Z'";

    private readonly IReadOnlyList<MigrationScript> _migrations;

    /// <summary>Takes the migrations to apply; they must be numbered 1, 2, 3, ... with no gaps.</summary>
    internal Migrator(IReadOnlyList<MigrationScript> migrations)
    {
        for (var i = 0; i < migrations.Count; i++)
        {
            if (migrations[i].Version != i + 1)
            {
                throw new InvalidOperationException(
                    $"Migrations must be numbered 1 to {migrations.Count} with no gaps or duplicates; found {migrations[i].Version} at position {i + 1}.");
            }
        }

        _migrations = migrations;
    }

    /// <summary>Applies every pending embedded migration to the database at <paramref name="databasePath"/>.</summary>
    public static void Migrate(string databasePath, string backupsFolder, DateTimeOffset utcNow) =>
        new Migrator(MigrationScript.LoadEmbedded()).Apply(databasePath, backupsFolder, utcNow);

    internal void Apply(string databasePath, string backupsFolder, DateTimeOffset utcNow)
    {
        using var connection = DbConnections.OpenWriter(databasePath);

        var current = (int)(Db.ScalarInt64(connection, $"PRAGMA user_version;") ?? 0);
        if (current > _migrations.Count)
        {
            throw new SchemaTooNewException(
                $"The database is at schema version {current}, but this app only knows versions up to {_migrations.Count}.");
        }

        // The runner owns the ledger; numbered migrations never create it.
        Db.Execute(connection, $"""
            CREATE TABLE IF NOT EXISTS schema_migration (
                version INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                sha256 TEXT NOT NULL,
                applied_at INTEGER NOT NULL
            ) STRICT;
            """);
        CheckLedger(connection, current);

        if (current == _migrations.Count)
        {
            return;
        }

        if (Db.ScalarInt64(connection, $"SELECT count(*) FROM sqlite_schema WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name <> 'schema_migration';") > 0)
        {
            BackUp(connection, current, backupsFolder, utcNow);
        }

        foreach (var migration in _migrations.Skip(current))
        {
            Db.SetSynchronous(connection, full: true);
            try
            {
                Db.ImmediateTransaction(connection, () =>
                {
                    Db.ExecuteScript(connection, migration);
                    Db.Execute(connection, $"INSERT INTO schema_migration (version, name, sha256, applied_at) VALUES ({migration.Version}, {migration.Name}, {migration.Sha256}, {utcNow.ToUnixTimeSeconds()});");
                    Db.SetUserVersion(connection, migration.Version);
                });
            }
            finally
            {
                Db.SetSynchronous(connection, full: false);
            }
        }
    }

    /// <summary>The ledger must list exactly versions 1..current, each with its script's current hash.</summary>
    private void CheckLedger(SqliteConnection connection, int current)
    {
        var rows = Db.Query(connection, $"SELECT version, sha256 FROM schema_migration ORDER BY version;", r => (Version: r.GetInt32(0), Sha256: r.GetString(1)));
        if (rows.Count != current || rows.Where((row, i) => row.Version != i + 1).Any())
        {
            throw new InvalidOperationException($"The migration ledger doesn't match user_version {current}.");
        }

        foreach (var (version, sha256) in rows)
        {
            if (_migrations[version - 1].Sha256 != sha256)
            {
                throw new InvalidOperationException(
                    $"Migration {version} ({_migrations[version - 1].Name}) changed after it was applied: a shipped migration must never be edited.");
            }
        }
    }

    /// <summary>VACUUM INTO a timestamped copy, check it, and keep only the newest backups.</summary>
    private static void BackUp(SqliteConnection connection, int version, string backupsFolder, DateTimeOffset utcNow)
    {
        Directory.CreateDirectory(backupsFolder);
        var stamp = utcNow.UtcDateTime.ToString(BackupTimeFormat, CultureInfo.InvariantCulture);
        var path = Path.Combine(backupsFolder, $"{BackupPrefix}{version}-{stamp}.db");

        Db.Execute(connection, $"PRAGMA wal_checkpoint(TRUNCATE);");
        Db.Execute(connection, $"VACUUM INTO {path};");

        string? check;
        using (var copy = DbConnections.OpenCopyReadOnly(path))
        {
            check = Db.ScalarString(copy, $"PRAGMA quick_check;");
        }

        if (check != "ok")
        {
            File.Delete(path);
            throw new InvalidOperationException($"The pre-migration backup failed quick_check: {check}");
        }

        var old = Directory.GetFiles(backupsFolder, BackupPrefix + "*.db")
            .Select(file => (File: file, Stamp: Path.GetFileNameWithoutExtension(file).Split('-')[^1]))
            .Where(b => DateTime.TryParseExact(b.Stamp, BackupTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            .OrderByDescending(b => b.Stamp, StringComparer.Ordinal)
            .Skip(BackupsKept);
        foreach (var (file, _) in old)
        {
            File.Delete(file);
        }
    }
}
