using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace JobRadar.Smoke.Sqlite;

internal sealed class SmokeFailure(string message) : Exception(message);

internal static class SmokeTest
{
    private const int RowCount = 1000;
    private const int UpdatedRowCount = 50;
    private const long ExpectedEngineerHits = 150;
    private const long ExpectedCafeHits = 850;
    private static readonly Version _minimumSqlite = new(3, 53, 2);

    // The pragma table from the data design: name, value to set, value read back.
    private static readonly (string Name, string Set, string Expected)[] _pragmas =
    [
        ("page_size", "4096", "4096"),
        ("auto_vacuum", "INCREMENTAL", "2"),
        ("journal_mode", "WAL", "wal"),
        ("synchronous", "NORMAL", "1"),
        ("foreign_keys", "ON", "1"),
        ("busy_timeout", "5000", "5000"),
        ("temp_store", "MEMORY", "2"),
        ("trusted_schema", "OFF", "0"),
        ("journal_size_limit", "33554432", "33554432"),
    ];

    public static void Run()
    {
        SQLitePCL.Batteries_V2.Init();
        Step("init", "SQLitePCL.Batteries_V2.Init()");

        var directory = Directory.CreateTempSubdirectory("jobradar-smoke-");
        try
        {
            RunIn(directory.FullName);
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        Check(!Directory.Exists(directory.FullName), "cleanup", "temp directory still exists");
        Step("cleanup", "deleted the temp directory");
    }

    private static void RunIn(string directory)
    {
        var databasePath = Path.Combine(directory, "smoke.db");
        using var connection = Open(databasePath, SqliteOpenMode.ReadWriteCreate);
        Step("open", databasePath);

        foreach (var (name, set, expected) in _pragmas)
        {
            Execute(connection, $"PRAGMA {name} = {set};");
            var actual = Scalar(connection, $"PRAGMA {name};");
            Check(actual == expected, "pragmas", $"{name} is {actual}, expected {expected}");
        }
        Step("pragmas", $"{_pragmas.Length} set and read back");

        var versionText = Scalar(connection, "SELECT sqlite_version();");
        var version = Version.Parse(versionText);
        Check(version >= _minimumSqlite, "version", $"SQLite {versionText} is older than {_minimumSqlite}");
        Check(Scalar(connection, "SELECT sqlite_compileoption_used('ENABLE_FTS5');") == "1", "version", "FTS5 is not compiled in");
        Step("version", $"SQLite {versionText}, FTS5 available");

        InTransaction(connection, () =>
        {
            Execute(connection, """
                CREATE TABLE posting (
                    id INTEGER PRIMARY KEY,
                    source_key TEXT NOT NULL UNIQUE,
                    title TEXT NOT NULL,
                    company TEXT NOT NULL,
                    updated_at INTEGER NOT NULL
                ) STRICT;
                CREATE VIRTUAL TABLE posting_fts USING fts5(
                    title, company,
                    content='', contentless_delete=1,
                    tokenize='unicode61 remove_diacritics 2',
                    detail=column
                );
                PRAGMA user_version = 1;
                """);
        });
        Check(Scalar(connection, "PRAGMA user_version;") == "1", "migrate", "user_version was not set");
        Step("migrate", "STRICT table and contentless FTS5 table created, user_version 1");

        InTransaction(connection, () =>
        {
            for (var i = 0; i < RowCount; i++)
            {
                var title = i % 10 == 0 ? "Senior Platform Engineer" : "Café Barista";
                Upsert(connection, i, title);
            }

            // Re-upsert existing keys to exercise ON CONFLICT DO UPDATE and the FTS sync.
            for (var i = 0; i < UpdatedRowCount; i++)
            {
                Upsert(connection, (i * 10) + 1, "Staff Data Engineer");
            }
        });
        var count = long.Parse(Scalar(connection, "SELECT count(*) FROM posting;"), CultureInfo.InvariantCulture);
        Check(count == RowCount, "upsert", $"{count} rows, expected {RowCount}");
        Step("upsert", $"{RowCount} rows plus {UpdatedRowCount} updates in one transaction, {count} rows");

        var engineers = Matches(connection, "engineer");
        var baristas = Matches(connection, "cafe");
        Check(engineers == ExpectedEngineerHits, "fts", $"'engineer' matched {engineers}, expected {ExpectedEngineerHits}");
        Check(baristas == ExpectedCafeHits, "fts", $"'cafe' matched {baristas}, expected {ExpectedCafeHits}");
        Step("fts", $"'engineer' {engineers} hits, 'cafe' (diacritics removed) {baristas} hits");

        var copyPath = Path.Combine(directory, "copy.db");
        using (var vacuum = connection.CreateCommand())
        {
            vacuum.CommandText = "VACUUM INTO $path;";
            vacuum.Parameters.AddWithValue("$path", copyPath);
            vacuum.ExecuteNonQuery();
        }
        using (var copy = Open(copyPath, SqliteOpenMode.ReadOnly))
        {
            var check = Scalar(copy, "PRAGMA quick_check;");
            Check(check == "ok", "vacuum", $"quick_check returned {check}");
            var copied = long.Parse(Scalar(copy, "SELECT count(*) FROM posting;"), CultureInfo.InvariantCulture);
            Check(copied == RowCount, "vacuum", $"copy has {copied} rows, expected {RowCount}");
        }
        Step("vacuum", "VACUUM INTO copy opened read-only, quick_check ok");

        var jsonPath = Path.Combine(directory, "export.json");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(ReadRows(connection), SmokeJsonContext.Default.ListPostingRow));
        using (var document = JsonDocument.Parse(File.ReadAllText(jsonPath)))
        {
            var exported = document.RootElement.GetArrayLength();
            Check(exported == RowCount, "export", $"JSON has {exported} rows, expected {RowCount}");
        }
        Step("export", $"{RowCount} rows exported through source-generated JSON");
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var builder = new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false };
        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        return connection;
    }

    private static void Upsert(SqliteConnection connection, int i, string title)
    {
        var key = $"synthetic-{i:D4}";
        var company = $"Example Company {i % 37}";

        using var upsert = connection.CreateCommand();
        upsert.CommandText = """
            INSERT INTO posting (source_key, title, company, updated_at)
            VALUES ($key, $title, $company, $updated)
            ON CONFLICT (source_key) DO UPDATE SET
                title = excluded.title,
                company = excluded.company,
                updated_at = excluded.updated_at
            RETURNING id;
            """;
        upsert.Parameters.AddWithValue("$key", key);
        upsert.Parameters.AddWithValue("$title", title);
        upsert.Parameters.AddWithValue("$company", company);
        upsert.Parameters.AddWithValue("$updated", 1_765_000_000L + i);
        var id = Convert.ToInt64(upsert.ExecuteScalar(), CultureInfo.InvariantCulture);

        using var delete = connection.CreateCommand();
        delete.CommandText = "DELETE FROM posting_fts WHERE rowid = $id;";
        delete.Parameters.AddWithValue("$id", id);
        delete.ExecuteNonQuery();

        using var insert = connection.CreateCommand();
        insert.CommandText = "INSERT INTO posting_fts (rowid, title, company) VALUES ($id, $title, $company);";
        insert.Parameters.AddWithValue("$id", id);
        insert.Parameters.AddWithValue("$title", title);
        insert.Parameters.AddWithValue("$company", company);
        insert.ExecuteNonQuery();
    }

    private static long Matches(SqliteConnection connection, string term)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM posting_fts WHERE posting_fts MATCH $term;";
        command.Parameters.AddWithValue("$term", term);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static List<PostingRow> ReadRows(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, source_key, title, company, updated_at FROM posting ORDER BY id;";
        using var reader = command.ExecuteReader();
        var rows = new List<PostingRow>();
        while (reader.Read())
        {
            rows.Add(new PostingRow(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt64(4)));
        }
        return rows;
    }

    private static void InTransaction(SqliteConnection connection, Action work)
    {
        Execute(connection, "BEGIN IMMEDIATE;");
        try
        {
            work();
            Execute(connection, "COMMIT;");
        }
        catch
        {
            Execute(connection, "ROLLBACK;");
            throw;
        }
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
    }

    private static void Check(bool condition, string step, string message)
    {
        if (!condition)
        {
            throw new SmokeFailure($"{step}: {message}");
        }
    }

    private static void Step(string step, string detail) => Console.WriteLine($"ok   {step,-8} {detail}");
}
