using System.Globalization;

namespace JobRadar.Data;

/// <summary>
/// The user's settings (migration 0001), each a text value under a key. A stored value that can't be used reads as the
/// setting's default. Writes go through the writer, each in its own immediate transaction; reads go through the reader.
/// </summary>
public sealed class SettingStore(WriterService writer, DatabaseReader reader, TimeProvider? time = null)
{
    public const string PostingWindowDaysKey = "posting_window_days";

    /// <summary>What the person is looking for, as JSON; the app reads and checks it.</summary>
    public const string ProfileKey = "profile";

    public const int MinPostingWindowDays = 1;
    public const int MaxPostingWindowDays = 90;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>
    /// How many days a posting is kept after it was first seen, read from the database each time. The default,
    /// <see cref="Pruner.DefaultWindowDays"/>, when the stored value is missing, isn't a whole number or is out of range.
    /// </summary>
    public int PostingWindowDays =>
        int.TryParse(Get(PostingWindowDaysKey), NumberStyles.None, CultureInfo.InvariantCulture, out var days)
            && days is >= MinPostingWindowDays and <= MaxPostingWindowDays
            ? days
            : Pruner.DefaultWindowDays;

    /// <summary>Saves how many days a posting is kept; outside 1 to 90 throws. The next prune uses it.</summary>
    public Task SetPostingWindowDaysAsync(int days, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, MinPostingWindowDays);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(days, MaxPostingWindowDays);
        return SetAsync(PostingWindowDaysKey, days.ToString(CultureInfo.InvariantCulture), cancellationToken);
    }

    /// <summary>The value stored under <paramref name="key"/>, or null when there's none.</summary>
    public string? Get(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return reader.Read(c => Db.ScalarString(c, $"SELECT value FROM setting WHERE key = {key};"));
    }

    /// <summary>Stores <paramref name="value"/> under <paramref name="key"/>, replacing any earlier value.</summary>
    public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        var at = _time.GetUtcNow().ToUnixTimeSeconds();
        return writer.WriteAsync(c => Db.Execute(c, $"""
            INSERT INTO setting (key, value, updated_at) VALUES ({key}, {value}, {at})
            ON CONFLICT (key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at;
            """), cancellationToken);
    }
}
