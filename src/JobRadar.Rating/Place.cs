using System.Text.RegularExpressions;

namespace JobRadar.Rating;

/// <summary>A wanted place or a posting's location, split into the pieces that are compared: "Columbus, OH" has two.</summary>
internal sealed partial class Place
{
    private static readonly HashSet<string> _joining = new(["in", "the", "or", "and"], StringComparer.Ordinal);

    private readonly List<List<PlaceItem>> _pieces;

    // The same text read with "LA" as the city, when nothing around it tells.
    private readonly Place? _or;

    private Place(List<List<PlaceItem>> pieces)
    {
        var all = pieces.SelectMany(piece => piece).ToList();
        _pieces = pieces.ConvertAll(piece => piece.ConvertAll(item => Decided(item, all, startsPiece: ReferenceEquals(item, piece[0]))));
        _or = _pieces.Exists(piece => piece.Exists(item => item.Or is not null)) ? new(_pieces.ConvertAll(piece => piece.ConvertAll(item => item.Or ?? item))) : null;
    }

    /// <summary>Whether anything is left once countries and phrases such as "worldwide" are taken out.</summary>
    public bool NamesAPlace => _pieces.Exists(piece => Local(piece).Count > 0);

    /// <summary>Whether it names a country, or a place that isn't one.</summary>
    public bool NamesAnything => NamesAPlace || _pieces.Exists(piece => piece.Exists(item => item.Kind == PlaceKind.Country));

    /// <summary>Whether it's only known names, codes and phrases such as "remote", without any other word but numbers.</summary>
    public bool IsOnlyKnownNames => _pieces.Count > 0 && _pieces.TrueForAll(piece => piece.TrueForAll(item => item.Kind != PlaceKind.Word || item.Words[0].All(char.IsAsciiDigit)));

    /// <summary>A posting's location, where codes count only in capitals.</summary>
    public static Place Location(string text) => new(Pieces(text).ConvertAll(piece => PlaceNames.Default.Parse(piece)));

    /// <summary>
    /// A place someone wants. People don't always write codes in capitals, so any case counts, but only for the last word,
    /// leaving out a country after it, or for a whole piece in capitals: the "La" of "La Crosse" isn't Louisiana.
    /// </summary>
    public static Place Wanted(string text)
    {
        var pieces = Pieces(text);
        var parsed = pieces.ConvertAll(piece => PlaceNames.Default.Parse(piece, wanted: true));
        var last = parsed.FindLastIndex(piece => !piece.TrueForAll(item => item.Kind == PlaceKind.Country));
        if (last >= 0)
        {
            parsed[last] = PlaceNames.Default.Parse(pieces[last], wanted: true, last: true);
        }

        return new(parsed);
    }

    /// <summary>
    /// Whether this location fits a wanted place: it has every piece of the place as whole words, or the place has every
    /// piece of it, leaving out countries. So "Ohio" fits "Columbus, OH", and "Columbus" fits "Columbus, OH". A text that
    /// can be read two ways fits when either does.
    /// </summary>
    public bool Fits(Place wanted) => FitsAsRead(wanted) || (_or?.Fits(wanted) ?? false) || (wanted._or is { } other && Fits(other));

    private bool FitsAsRead(Place wanted) =>
        wanted._pieces.TrueForAll(piece => Has(Words(piece)) || (piece is [{ Kind: PlaceKind.Country } country] && _pieces.Exists(p => p.Exists(item => item.Country == country.Country))))
        || (NamesAPlace && _pieces.Select(Local).Where(words => words.Count > 0).All(wanted.Has));

    // "LA" is the state after another word, as in "Lafayette, LA", and the city before another state, as in "LA, CA" or
    // "West LA, CA". On its own it can be either.
    private static PlaceItem Decided(PlaceItem item, List<PlaceItem> all, bool startsPiece)
    {
        if (item.Or is not { } city)
        {
            return item;
        }

        var at = all.FindIndex(other => ReferenceEquals(other, item));
        var afterWord = at > 0 && all[at - 1] is { Kind: PlaceKind.Word } before && !_joining.Contains(before.Words[0]);
        var beforeState = at + 1 < all.Count && all[at + 1].Kind == PlaceKind.Region;
        return afterWord && (startsPiece || !beforeState) ? item with { Or = null } : beforeState ? city : item;
    }

    // As whole words of one piece, and not as a part of a longer name: "Virginia" isn't in "West Virginia".
    private bool Has(List<string> phrase) =>
        phrase.Count > 0 && _pieces.Exists(piece =>
        {
            var words = piece.SelectMany(item => item.Words.Select(word => (Word: word, Item: item))).ToList();
            return Enumerable.Range(0, Math.Max(0, words.Count - phrase.Count + 1)).Any(at =>
                !phrase.Where((word, i) => word != words[at + i].Word).Any()
                && !(words[at].Item.Words.Count > phrase.Count && ReferenceEquals(words[at].Item, words[at + phrase.Count - 1].Item)));
        });

    private static List<string> Words(List<PlaceItem> piece) => [.. piece.SelectMany(item => item.Words)];

    // A piece's words without the phrases that name no place and the countries at its end: "Hybrid in Toronto, Canada"
    // is "toronto".
    private static List<string> Local(List<PlaceItem> piece)
    {
        var named = piece.Where(item => item.Kind != PlaceKind.NoPlace).ToList();
        while (named.Count > 0 && named[^1].Kind == PlaceKind.Country)
        {
            named.RemoveAt(named.Count - 1);
        }

        return named.Count < piece.Count
            ? [.. Words(named).SkipWhile(_joining.Contains).Reverse().SkipWhile(_joining.Contains).Reverse()]
            : Words(named);
    }

    // Split at commas, semicolons, slashes, bars and spaced dashes, and at the hyphens around a code: "US-OH-Columbus".
    private static List<string> Pieces(string text)
    {
        var pieces = Separators().Split(text).Where(piece => !string.IsNullOrWhiteSpace(piece)).ToList();
        return [.. pieces.SelectMany(piece => Hyphenated().Replace(piece, match => BreakAtCodes(match.Value)).Split('\n'))];
    }

    private static string BreakAtCodes(string word)
    {
        var parts = word.Split('-');
        if (PlaceNames.Default.Parse(word) is [{ Kind: PlaceKind.NoPlace }])
        {
            return word;
        }

        return parts.Skip(1).Aggregate((Text: parts[0], Last: parts[0]), (at, next) =>
            ($"{at.Text}{(PlaceNames.Default.IsCode(at.Last) || PlaceNames.Default.IsCode(next) ? '\n' : '-')}{next}", next)).Text;
    }

    [GeneratedRegex(@"[,;/|\n]|\s[-\u2010-\u2015]\s")]
    private static partial Regex Separators();

    [GeneratedRegex(@"[^\s-]+(-[^\s-]+)+")]
    private static partial Regex Hyphenated();
}
