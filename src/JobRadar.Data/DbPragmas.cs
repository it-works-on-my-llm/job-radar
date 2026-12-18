namespace JobRadar.Data;

/// <summary>
/// The pragma settings from the data design. PRAGMA statements can't take bound parameters, so
/// <see cref="Db"/> builds their text from this fixed whitelist of constants and nothing else.
/// </summary>
public static class DbPragmas
{
    public const int BusyTimeoutMs = 5000;
    public const int PageSize = 4096;
    public const string AutoVacuum = "INCREMENTAL";
    public const string JournalMode = "WAL";
    public const string Synchronous = "NORMAL";
    public const string SynchronousDuringMigration = "FULL";
    public const string ForeignKeys = "ON";
    public const string TempStore = "MEMORY";
    public const string TrustedSchema = "OFF";
    public const int JournalSizeLimitBytes = 32 * 1024 * 1024;

    /// <summary>Negative cache sizes are in KiB: 16 MiB for the writer, 4 MiB per reader.</summary>
    public const int WriterCacheSizeKib = -16384;
    public const int ReaderCacheSizeKib = -4096;

    /// <summary>
    /// The writer's maintenance statements, run whole: optimize at open (0x10002 also analyzes
    /// tables that were never analyzed), hourly and on close, and the WAL checkpoint on close.
    /// </summary>
    public const string OptimizeAtOpen = "PRAGMA optimize=0x10002;";
    public const string Optimize = "PRAGMA optimize;";
    public const string CheckpointTruncate = "PRAGMA wal_checkpoint(TRUNCATE);";

    /// <summary>
    /// The pruner's space reclaim: one step returns at most 1,000 free pages to the file system (the
    /// database uses incremental auto_vacuum), and freelist_count reads how many pages are still free.
    /// </summary>
    public const string IncrementalVacuumStep = "PRAGMA incremental_vacuum(1000);";
    public const string FreelistCount = "PRAGMA freelist_count;";

    /// <summary>The writer's set on every open.</summary>
    private static readonly IReadOnlyList<(string Name, string Value)> _writer =
    [
        ("busy_timeout", Text(BusyTimeoutMs)),
        ("journal_mode", JournalMode),
        ("synchronous", Synchronous),
        ("foreign_keys", ForeignKeys),
        ("temp_store", TempStore),
        ("trusted_schema", TrustedSchema),
        ("journal_size_limit", Text(JournalSizeLimitBytes)),
        ("cache_size", Text(WriterCacheSizeKib)),
    ];

    /// <summary>
    /// The writer's set on an empty file. page_size and auto_vacuum only take effect before the
    /// first table, and setting auto_vacuum on an existing database rewrites its header on every
    /// open, so they're applied only here, ahead of journal_mode.
    /// </summary>
    private static readonly IReadOnlyList<(string Name, string Value)> _newWriter =
        [("page_size", Text(PageSize)), ("auto_vacuum", AutoVacuum), .. _writer];

    /// <summary>The readers' set: no page_size or auto_vacuum setup, and a smaller cache.</summary>
    private static readonly IReadOnlyList<(string Name, string Value)> _reader =
    [
        ("busy_timeout", Text(BusyTimeoutMs)),
        ("journal_mode", JournalMode),
        ("synchronous", Synchronous),
        ("foreign_keys", ForeignKeys),
        ("temp_store", TempStore),
        ("trusted_schema", TrustedSchema),
        ("journal_size_limit", Text(JournalSizeLimitBytes)),
        ("cache_size", Text(ReaderCacheSizeKib)),
    ];

    /// <summary>The pragma set for a connection role; the only way pragma text reaches <see cref="Db"/>.</summary>
    internal static IReadOnlyList<(string Name, string Value)> For(ConnectionRole role, bool newDatabase) => role switch
    {
        ConnectionRole.Writer => newDatabase ? _newWriter : _writer,
        ConnectionRole.Reader => _reader,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };

    internal static string Statement(MaintenancePragma pragma) => pragma switch
    {
        MaintenancePragma.OptimizeAtOpen => OptimizeAtOpen,
        MaintenancePragma.Optimize => Optimize,
        MaintenancePragma.CheckpointTruncate => CheckpointTruncate,
        MaintenancePragma.IncrementalVacuumStep => IncrementalVacuumStep,
        MaintenancePragma.FreelistCount => FreelistCount,
        _ => throw new ArgumentOutOfRangeException(nameof(pragma), pragma, null),
    };

    private static string Text(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Which pragma set a connection gets: the single writer or a read-only reader.</summary>
internal enum ConnectionRole
{
    Writer,
    Reader,
}

/// <summary>The fixed maintenance statements the writer runs; see <see cref="DbPragmas"/>.</summary>
internal enum MaintenancePragma
{
    OptimizeAtOpen,
    Optimize,
    CheckpointTruncate,
    IncrementalVacuumStep,
    FreelistCount,
}
