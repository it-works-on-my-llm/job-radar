namespace JobRadar.Data.Tests;

public sealed class SettingStoreTests : IAsyncDisposable
{
    private readonly TempDatabase _database = new();
    private readonly WriterService _writer;
    private readonly DatabaseReader _reader;
    private readonly SettingStore _settings;

    public SettingStoreTests()
    {
        Migrator.Migrate(_database.Path, _database.BackupsFolder, DateTimeOffset.UnixEpoch);
        _writer = new WriterService(_database.Path);
        _reader = new DatabaseReader(_database.Path);
        _settings = new SettingStore(_writer, _reader);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        _database.Dispose();
    }

    [Fact]
    public async Task AValueIsMissingUntilSetAndThenReplaced()
    {
        Assert.Null(_settings.Get("k"));

        await _settings.SetAsync("k", "first", Ct);
        await _settings.SetAsync("k", "second", Ct);

        Assert.Equal("second", _settings.Get("k"));
        Assert.Equal(1, _reader.Read(c => Db.ScalarInt64(c, $"SELECT count(*) FROM setting WHERE updated_at > 0;")));
    }

    [Fact]
    public async Task PostingWindowDaysIsSevenUntilSavedAndTakesOneToNinety()
    {
        Assert.Equal(7, _settings.PostingWindowDays);

        foreach (var days in new[] { 1, 14, 90 })
        {
            await _settings.SetPostingWindowDaysAsync(days, Ct);
            Assert.Equal(days, _settings.PostingWindowDays);
        }

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _settings.SetPostingWindowDaysAsync(0, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _settings.SetPostingWindowDaysAsync(91, Ct));
        Assert.Equal("90", _settings.Get("posting_window_days"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ten")]
    [InlineData("14.5")]
    [InlineData("-14")]
    [InlineData("0")]
    [InlineData("91")]
    [InlineData("99999999999")]
    public async Task ABadStoredWindowReadsAsTheDefault(string stored)
    {
        await _settings.SetAsync(SettingStore.PostingWindowDaysKey, stored, Ct);

        Assert.Equal(7, _settings.PostingWindowDays);
    }
}
