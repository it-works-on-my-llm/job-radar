using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JobRadar.Rating;
using JobRadar.Sources.RichText;

namespace JobRadar.App.ViewModels;

/// <summary>One factor's slice of the score bar: its points out of 100 as a width in the bar.</summary>
public sealed record ScoreSegment(string Factor, double Points, double Width);

/// <summary>A factor's line under the bar: its name, points out of its maximum, and what it found in words.</summary>
public sealed record FactorLine(string Name, string Points, string Evidence);

/// <summary>What the detail pane shows for one posting, built off the UI thread.</summary>
public sealed record PostingDetailContent(
    string Title, string Facts, string ScoreLine, bool IsScored, IReadOnlyList<ScoreSegment> Segments, double ThresholdLeft, string BarName,
    IReadOnlyList<FactorLine> Factors, IReadOnlyList<string> Knockouts, string Verdict, Uri? Original)
{
    public const string NoDescription = "No description stored.";

    /// <summary>The decoded description; null when none is stored or it can't be decoded.</summary>
    public RichDocument? Description { get; init; }

    /// <summary>The stored bytes <see cref="Description"/> was decoded from, to tell whether they changed.</summary>
    internal byte[]? StoredDescription { get; init; }

    /// <summary>Shown instead of the description when there isn't one to show; null otherwise.</summary>
    public string? DescriptionMessage => Description is null ? NoDescription : null;

    /// <summary>Only absolute http and https addresses are ever offered to open.</summary>
    public static bool IsWeb(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return uri.IsAbsoluteUri && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
    }

    /// <summary>The score bar's width; a segment is its points out of 100 of it.</summary>
    public const double BarWidth = 320;

    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    /// <summary>
    /// The page's content, or null when the posting is no longer stored. With <paramref name="shown"/>, what the pane shows
    /// now, a description whose stored bytes are the same stays the same document, so the pane doesn't build it again.
    /// </summary>
    public static PostingDetailContent? From(DetailPage page, PostingDetailContent? shown = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Detail is not { Item: var item } detail)
        {
            return null;
        }

        var content = Build(page, detail, item) with { StoredDescription = detail.Description };
        if (shown?.StoredDescription is { } before && detail.Description is { } now && now.AsSpan().SequenceEqual(before))
        {
            return content with { Description = shown.Description };
        }

        return content with { Description = detail.Description is { } stored && RichDocumentCodec.TryDecode(stored, out var document) ? document : null };
    }

    private static PostingDetailContent Build(DetailPage page, JobRadar.Data.PostingDetail detail, JobRadar.Data.PostingListItem item)
    {
        var facts = string.Join(", ", new[] { item.Company, item.FirstLocation, PostingRowViewModel.Workplace(item.Workplace) }.Where(s => !string.IsNullOrEmpty(s)));
        var original = Uri.TryCreate(detail.ListingUrl, UriKind.Absolute, out var uri) && IsWeb(uri) ? uri : null;
        if (detail.Score is not { } score)
        {
            return new(item.Title, facts, "Not scored yet.", false, [], 0, "", [], [], "", original);
        }

        var line = string.Create(Culture, $"Score {Math.Floor(score.Score):0}");
        ScoreResult result;
        try
        {
            result = ScoreExplanation.Decode(score.Explanation);
        }
        catch (InvalidDataException)
        {
            return new(item.Title, facts, line, false, [], 0, "", [], [], "Couldn't read how this score was worked out.", original);
        }

        var segments = result.Factors.Where(f => f.Points > 0).Select(f => new ScoreSegment(f.Id, f.Points, f.Points / 100 * BarWidth)).ToList();
        var barName = string.Join(", ", segments.Select(s => string.Create(Culture, $"{s.Factor} {s.Points:0.#} points")))
            + string.Create(Culture, $"; Curated at {page.Threshold:0.#}");
        var factors = result.Factors.Select(f => new FactorLine(f.Id, string.Create(Culture, $"{f.Points:0.#} of {f.Max:0.#} points"), f.Missing ? "missing" : Words(f.Evidence))).ToList();
        var knockouts = result.Knockouts.Select(k => $"Knock-out {k.Id}: {Words(k.Evidence)}").ToList();
        var verdict = result.Excluded ? "Excluded by a knock-out" : result.Curated ? "Curated" : string.Create(Culture, $"{result.Gap:0.#} points below Curated");
        return new(item.Title, facts, line, true, segments, Math.Clamp(page.Threshold, 0, 100) / 100 * BarWidth, "Score bar: " + barName, factors, knockouts, verdict, original);
    }

    // What a factor or knock-out read, in words: whichever evidence it has.
    private static string Words(Evidence evidence)
    {
        var parts = new List<string>();
        if (evidence.Matches.Count > 0)
        {
            parts.Add("matched " + string.Join(", ", evidence.Matches.Select(m => $"{m.Term} ({m.Field.ToString().ToLowerInvariant()})").Distinct(StringComparer.Ordinal)));
        }

        if (evidence.Workplace is { } workplace)
        {
            parts.Add("work mode " + (workplace == "onsite" ? "on-site" : workplace));
        }

        if (evidence.AnnualSalary is { } salary)
        {
            parts.Add(string.Create(Culture, $"salary {salary:N0} {evidence.Currency} a year").Replace("  ", " ", StringComparison.Ordinal));
        }

        if (evidence.Hours is { } hours)
        {
            parts.Add(string.Create(Culture, $"posted {hours:N0} {(Math.Round(hours) == 1 ? "hour" : "hours")} ago"));
        }

        if (evidence.Company is { } company)
        {
            parts.Add("company " + company);
        }

        return parts.Count == 0 ? "nothing found" : string.Join("; ", parts);
    }
}

/// <summary>
/// The detail pane: loads the selected posting off the UI thread, a newer selection superseding an older load, updates
/// it in place when postings change, and opens the original listing only after the full address has been shown and confirmed.
/// </summary>
public sealed partial class PostingDetailViewModel(Func<long, DetailPage> read, Func<Uri, Task> open) : ObservableObject
{
    public const string NothingSelected = "Select a posting to see its details.";

    public const string NoLongerStored = "This posting is no longer stored.";

    private int _version;

    // Reads are numbered as they start, so one that finishes late never replaces what a later one showed.
    private int _lastRead;
    private int _shownRead;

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

        var number = ++_lastRead;
        string? message;
        PostingDetailContent? content;
        try
        {
            content = await Task.Run(() => PostingDetailContent.From(read(row.Id)));
            message = content is null ? NoLongerStored : null;
        }
#pragma warning disable CA1031 // A failed read shows a message in the pane rather than crashing the window.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            (content, message) = (null, "Couldn't load this posting.");
        }

        if (version == _version && number > _shownRead)
        {
            (Content, Message, _shownRead) = (content, message, number);
        }
    }

    /// <summary>
    /// Reads the shown posting again and updates it in place: a question about opening a page stays, and so does an
    /// unchanged description. A failed read keeps what's shown, and a newer selection wins. Call on the UI thread.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (Row is not { Id: var id })
        {
            return;
        }

        var (version, number, shown) = (_version, ++_lastRead, Content);
        PostingDetailContent? content;
        try
        {
            content = await Task.Run(() => PostingDetailContent.From(read(id), shown));
        }
#pragma warning disable CA1031 // A failed read keeps the details already shown; the next change tries again.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            return;
        }

        if (version == _version && number > _shownRead)
        {
            (Content, Message, _shownRead) = (content, content is null ? NoLongerStored : null, number);
            PendingOpen = content is null ? null : PendingOpen;
        }
    }

    /// <summary>Asks to open the original listing; only http and https addresses are ever offered.</summary>
    [RelayCommand]
    private void OpenOriginal() => RequestOpen(Content?.Original);

    /// <summary>Asks to open a link from the description, shown first like the original; non-web addresses are ignored.</summary>
    [RelayCommand]
    private void RequestOpen(Uri? uri) => PendingOpen = uri is not null && PostingDetailContent.IsWeb(uri) ? uri : null;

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
