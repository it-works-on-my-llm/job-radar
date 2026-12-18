using System.Collections.Immutable;

namespace JobRadar.Sources.RichText;

/// <summary>A sanitized description: only text structure, never markup, scripts or attributes.</summary>
public sealed record RichDocument(ImmutableArray<Block> Blocks);

public abstract record Block;

public sealed record Paragraph(ImmutableArray<Inline> Inlines) : Block;

/// <summary>Level is 1 to 4; h5 and h6 become 4.</summary>
public sealed record Heading(int Level, ImmutableArray<Inline> Inlines) : Block;

public sealed record ListBlock(bool Ordered, ImmutableArray<ListItem> Items) : Block;

public sealed record ListItem(ImmutableArray<Block> Blocks);

public sealed record Blockquote(ImmutableArray<Block> Blocks) : Block;

/// <summary>Literal text, whitespace kept.</summary>
public sealed record Preformatted(string Text) : Block;

public abstract record Inline;

public sealed record Text(string Value) : Inline;

public sealed record Bold(ImmutableArray<Inline> Inlines) : Inline;

public sealed record Italic(ImmutableArray<Inline> Inlines) : Inline;

public sealed record Code(string Text) : Inline;

/// <summary>Href is always an absolute http or https URL.</summary>
public sealed record Link(Uri Href, ImmutableArray<Inline> Inlines) : Inline;

public sealed record LineBreak : Inline;

/// <summary>
/// Truncated: the input or node limit cut content, or a contact match timed out and its text was removed.
/// DroppedElements: elements removed with their contents. ContactsRemoved: emails and phones replaced.
/// </summary>
public sealed record SanitizeReport(bool Truncated, int DroppedElements, int ContactsRemoved);
