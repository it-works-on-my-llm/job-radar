using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JobRadar.Sources;
using Microsoft.Data.Sqlite;

namespace JobRadar.App.ViewModels;

/// <summary>A choice of board type for a pasted key; Id is null for "From the address".</summary>
public sealed record BoardTypeChoice(string? Id, string Name);

/// <summary>
/// What the Sources page reads and writes. <see cref="List"/> touches the database, so callers run it off the UI thread.
/// </summary>
public sealed record SourcesData(
    Func<IReadOnlyList<BoardStatus>> List,
    Func<string, string?, Task<AddBoardResult>> Add,
    Func<long, bool, Task> SetEnabled,
    Func<long, bool> FetchNow,
    IReadOnlyList<(string Id, string Name)> Types)
{
    public static SourcesData From(AppHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return new(host.ListBoards, (text, type) => host.AddBoardAsync(text, type), (id, enabled) => host.SetBoardEnabledAsync(id, enabled), host.FetchNow, host.BoardTypes);
    }
}

/// <summary>
/// The Sources page: adds boards one at a time, lists every board with its last run, and turns boards on or off or
/// fetches them now. Reads and writes run off the UI thread; at most one load runs, and reloads asked for meanwhile
/// become one more load after it.
/// </summary>
public sealed partial class SourcesViewModel : ObservableObject
{
    public const string EmptyText = "No boards yet. Paste a board address to start.";

    public const string FromAddress = "From the address";

    // SQLITE_CONSTRAINT_UNIQUE: the database refused a second row for the same definition and key.
    private const int UniqueConstraint = 2067;

    private readonly SourcesData _data;
    private readonly TimeProvider _time;
    private Task _loading = Task.CompletedTask;
    private bool _again;

    public SourcesViewModel(SourcesData data, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(data);
        (_data, _time) = (data, time);
        Types = [new(null, FromAddress), .. data.Types.Select(t => new BoardTypeChoice(t.Id, t.Name))];
        SelectedType = Types[0];
    }

    /// <summary>Raised on the UI thread when a change couldn't be saved.</summary>
    public event EventHandler? WriteFailed;

    /// <summary>Raised on the UI thread after a board was added or turned on or off.</summary>
    public event EventHandler? WriteSucceeded;

    public IReadOnlyList<BoardTypeChoice> Types { get; }

    [ObservableProperty]
    public partial BoardTypeChoice SelectedType { get; set; }

    [ObservableProperty]
    public partial string Input { get; set; } = "";

    /// <summary>True while an add runs; Add is off, and a second submit meanwhile does nothing.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial bool IsAdding { get; private set; }

    /// <summary>What the last add did, in plain words.</summary>
    [ObservableProperty]
    public partial string Message { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial IReadOnlyList<BoardRowViewModel> Rows { get; private set; } = [];

    /// <summary>True once the first load has finished.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoaded { get; private set; }

    public bool IsEmpty => IsLoaded && Rows.Count == 0;

    /// <summary>Loads the boards again, or queues one more load if one is running. Call on the UI thread.</summary>
    public Task ReloadAsync()
    {
        if (!_loading.IsCompleted)
        {
            _again = true;
            return _loading;
        }

        return _loading = LoadAsync();
    }

    internal async Task SetEnabledAsync(BoardRowViewModel row, bool enabled)
    {
        await WriteAsync(() => _data.SetEnabled(row.Id, enabled));
        await ReloadAsync();
    }

    internal Task FetchNowAsync(BoardRowViewModel row)
    {
        Message = _data.FetchNow(row.Id) ? $"Fetching {row.Name} now." : $"{row.Name} is off, so it isn't fetched.";
        return ReloadAsync();
    }

    private async Task LoadAsync()
    {
        do
        {
            _again = false;
            try
            {
                var boards = await Task.Run(_data.List);
                var now = _time.GetUtcNow();
                Rows = [.. boards.Select(board => new BoardRowViewModel(board, now, this))];
            }
#pragma warning disable CA1031 // A failed read keeps the rows already shown; the message says so.
            catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
            {
                Message = "Couldn't load the boards.";
            }

            IsLoaded = true;
        }
        while (_again);
    }

    // One add at a time: the Add button and Enter are off while one runs, and a call that gets here anyway returns.
    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddAsync()
    {
        if (IsAdding)
        {
            return;
        }

        IsAdding = true;
        try
        {
            await AddOnceAsync();
        }
        finally
        {
            IsAdding = false;
        }
    }

    private bool CanAdd() => !IsAdding;

    private async Task AddOnceAsync()
    {
        var (text, type) = (Input, SelectedType.Id);
        AddBoardResult result;
        try
        {
            result = await Task.Run(() => _data.Add(text, type));
        }
        catch (SqliteException exception) when (exception.SqliteExtendedErrorCode == UniqueConstraint)
        {
            result = new(AddBoardOutcome.AlreadyThere, null, null);
        }
#pragma warning disable CA1031 // A failed add is reported in the status line, not thrown at the button.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            WriteFailed?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (result.Outcome == AddBoardOutcome.Rejected)
        {
            Message = result.Reason ?? "";
            return;
        }

        if (result.Outcome == AddBoardOutcome.Added)
        {
            WriteSucceeded?.Invoke(this, EventArgs.Empty);
        }

        await ReloadAsync();
        var name = Rows.FirstOrDefault(r => r.Id == result.SourceId)?.Name ?? "That board";
        if (result.Outcome == AddBoardOutcome.Added)
        {
            Message = $"Added {name}. Fetching it now.";
            Input = "";
        }
        else
        {
            Message = $"{name} is already tracked.";
        }
    }

    private async Task WriteAsync(Func<Task> write)
    {
        try
        {
            await Task.Run(write);
            WriteSucceeded?.Invoke(this, EventArgs.Empty);
        }
#pragma warning disable CA1031 // A failed write is reported in the status line; the reload shows what's stored.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            WriteFailed?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>One board as the Sources page shows it. Switching it on or off saves at once.</summary>
public sealed partial class BoardRowViewModel : ObservableObject
{
    private readonly SourcesViewModel _owner;
    private readonly bool _ready;

    public BoardRowViewModel(BoardStatus board, DateTimeOffset now, SourcesViewModel owner)
    {
        ArgumentNullException.ThrowIfNull(board);
        (Board, _owner) = (board, owner);
        LastRun = RunWords.LastRun(board.LastRun, now);
        IsEnabled = board.Enabled;
        _ready = true;
    }

    public BoardStatus Board { get; }

    public long Id => Board.Id;

    public string Name => Board.DisplayName;

    public string TypeName => Board.DefinitionName;

    public string Key => Board.BoardKey;

    /// <summary>The type, and the key when the name is something else.</summary>
    public string Details => Name == Key ? TypeName : $"{TypeName} \u00b7 {Key}";

    public string LastRun { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    [NotifyCanExecuteChangedFor(nameof(FetchNowCommand))]
    public partial bool IsEnabled { get; set; }

    /// <summary>What a screen reader says for the row: name, type, on or off, and the last run.</summary>
    public string AccessibleName => $"{Name}, {TypeName}, {(IsEnabled ? "on" : "off")}, {LastRun}";

    partial void OnIsEnabledChanged(bool value)
    {
        if (_ready)
        {
            _ = _owner.SetEnabledAsync(this, value);
        }
    }

    [RelayCommand(CanExecute = nameof(IsEnabled))]
    private Task FetchNowAsync() => _owner.FetchNowAsync(this);
}
