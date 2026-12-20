using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace JobRadar.App.ViewModels;

/// <summary>What the detail pane shows for one posting, built off the UI thread.</summary>
public sealed record PostingDetailContent(string Title, string Facts, string ScoreLine, Uri? Original)
{
    public static PostingDetailContent? From(DetailPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Detail is not { Item: var item } detail)
        {
            return null;
        }

        var facts = string.Join(", ", new[] { item.Company, item.FirstLocation, PostingRowViewModel.Workplace(item.Workplace) }.Where(s => !string.IsNullOrEmpty(s)));
        var original = Uri.TryCreate(detail.ListingUrl, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri : null;
        var line = detail.Score is { } score ? string.Create(CultureInfo.CurrentCulture, $"Score {Math.Floor(score.Score):0}") : "Not scored yet.";
        return new(item.Title, facts, line, original);
    }
}

/// <summary>
/// The detail pane: loads the selected posting off the UI thread, a newer selection superseding an older load, and
/// opens the original listing only after the full address has been shown and confirmed.
/// </summary>
public sealed partial class PostingDetailViewModel(Func<long, DetailPage> read, Func<Uri, Task> open) : ObservableObject
{
    public const string NothingSelected = "Select a posting to see its details.";

    private int _version;

    /// <summary>The selected row, for its live state; null when nothing is selected.</summary>
    [ObservableProperty]
    public partial PostingRowViewModel? Row { get; private set; }

    [ObservableProperty]
    public partial PostingDetailContent? Content { get; private set; }

    /// <summary>Shown instead of the details: nothing selected, or the posting couldn't be loaded.</summary>
    [ObservableProperty]
    public partial string? Message { get; private set; } = NothingSelected;

    /// <summary>The address waiting for "Open" or "Cancel"; null when nothing is being confirmed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PendingUrl))]
    public partial Uri? PendingOpen { get; private set; }

    public string PendingUrl => PendingOpen?.OriginalString ?? "";

    /// <summary>Shows <paramref name="row"/>'s posting. Call on the UI thread; a later call wins over an earlier one.</summary>
    public async Task ShowAsync(PostingRowViewModel? row)
    {
        var same = row?.Id == Row?.Id && Content is not null;
        Row = row;
        if (same)
        {
            return;
        }

        var version = ++_version;
        PendingOpen = null;
        Content = null;
        Message = row is null ? NothingSelected : null;
        if (row is null)
        {
            return;
        }

        string? message;
        PostingDetailContent? content;
        try
        {
            content = await Task.Run(() => PostingDetailContent.From(read(row.Id)));
            message = content is null ? "This posting is no longer stored." : null;
        }
#pragma warning disable CA1031 // A failed read shows a message in the pane rather than crashing the window.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            (content, message) = (null, "Couldn't load this posting.");
        }

        if (version == _version)
        {
            (Content, Message) = (content, message);
        }
    }

    /// <summary>Asks to open the original listing; only http and https addresses are ever offered.</summary>
    [RelayCommand]
    private void OpenOriginal() => PendingOpen = Content?.Original;

    [RelayCommand]
    private Task ConfirmOpen()
    {
        var uri = PendingOpen;
        PendingOpen = null;
        return uri is null ? Task.CompletedTask : open(uri);
    }

    [RelayCommand]
    private void CancelOpen() => PendingOpen = null;
}
