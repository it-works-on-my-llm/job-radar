using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using JobRadar.Extraction.Text;

namespace JobRadar.Rating;

/// <summary>A concept term found in a posting: where it is in the original text, by UTF-16 index and length.</summary>
public sealed record ConceptMatch(string ConceptId, string Term, TextField Field, int Start, int Length);

/// <summary>A concept term as folded tokens.</summary>
public sealed record TermEntry(string ConceptId, string Term, ImmutableArray<string> Tokens);

/// <summary>Finds concept terms in text as whole token sequences, longest term first.</summary>
public sealed class ConceptMatcher(FrozenDictionary<string, ImmutableArray<TermEntry>> index)
{
    /// <summary>Terms by their first token, longest first; ties keep the rule set's order.</summary>
    public FrozenDictionary<string, ImmutableArray<TermEntry>> Index { get; } = index;

    /// <summary>
    /// Every match in <paramref name="text"/>, left to right. At each token the longest term across all concepts
    /// that matches there wins, and the scan continues after it. Text is normalized, tokenized and folded the way
    /// terms are; a symbol in the text never matches, so a term doesn't run across punctuation.
    /// </summary>
    public IReadOnlyList<ConceptMatch> Match(string text, TextField field)
    {
        ArgumentNullException.ThrowIfNull(text);
        var normalized = Normalizer.Normalize(text);
        var tokens = Tokenizer.Tokenize(normalized);
        var keys = tokens.Select(t => t.Kind == TokenKind.Symbol ? null : Normalizer.FoldKey(normalized.Text.Substring(t.Start, t.Length))).ToArray();
        var matches = new List<ConceptMatch>();
        var i = 0;
        while (i < keys.Length)
        {
            if (keys[i] is { } key && Index.TryGetValue(key, out var entries) && entries.FirstOrDefault(e => At(keys, i, e.Tokens)) is { } hit)
            {
                var first = tokens[i];
                var last = tokens[i + hit.Tokens.Length - 1];
                var start = normalized.Map[first.Start];
                var lastElement = normalized.Map[last.Start + last.Length - 1];
                var end = lastElement + StringInfo.GetNextTextElementLength(text, lastElement);
                matches.Add(new(hit.ConceptId, hit.Term, field, start, end - start));
                i += hit.Tokens.Length;
            }
            else
            {
                i++;
            }
        }

        return matches;
    }

    private static bool At(string?[] keys, int i, ImmutableArray<string> term)
    {
        if (i + term.Length > keys.Length)
        {
            return false;
        }

        for (var j = 0; j < term.Length; j++)
        {
            if (!string.Equals(keys[i + j], term[j], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
