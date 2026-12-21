using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using JobRadar.App.ViewModels;
using Doc = JobRadar.Sources.RichText;

namespace JobRadar.App.Views;

/// <summary>
/// Shows a sanitized description natively: one selectable text block per paragraph or heading, lists with their
/// bullets or numbers, and links as hyperlink buttons that run <see cref="OpenLink"/> with their address. Only http
/// and https links are buttons; any other link shows as its plain text. Colours come from the theme.
/// </summary>
public sealed class RichDocumentView : StackPanel
{
    public static readonly StyledProperty<Doc.RichDocument?> DocumentProperty = AvaloniaProperty.Register<RichDocumentView, Doc.RichDocument?>(nameof(Document));

    public static readonly StyledProperty<ICommand?> OpenLinkProperty = AvaloniaProperty.Register<RichDocumentView, ICommand?>(nameof(OpenLink));

    private static readonly double[] _headingSizes = [20, 18, 16, 15];

    // Links capture the open command when they're built, so a command bound after the document rebuilds them too.
    static RichDocumentView()
    {
        DocumentProperty.Changed.AddClassHandler<RichDocumentView>((view, _) => view.Render());
        OpenLinkProperty.Changed.AddClassHandler<RichDocumentView>((view, _) => view.Render());
    }

    public RichDocumentView() => Spacing = 8;

    public Doc.RichDocument? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    /// <summary>Run with a link's <see cref="Uri"/> when it's activated; it asks before anything opens.</summary>
    public ICommand? OpenLink
    {
        get => GetValue(OpenLinkProperty);
        set => SetValue(OpenLinkProperty, value);
    }

    private void Render()
    {
        Children.Clear();
        foreach (var block in Document?.Blocks ?? [])
        {
            Children.Add(Block(block));
        }
    }

    private Control Block(Doc.Block block) => block switch
    {
        Doc.Heading heading => Text(heading.Inlines, _headingSizes[Math.Clamp(heading.Level, 1, 4) - 1], FontWeight.SemiBold),
        Doc.Paragraph paragraph => Text(paragraph.Inlines),
        Doc.ListBlock list => List(list),
        Doc.Blockquote quote => Quote(quote),
        Doc.Preformatted pre => new SelectableTextBlock { Text = pre.Text, FontFamily = FontFamily.Parse("monospace"), TextWrapping = TextWrapping.Wrap },
        _ => new StackPanel(),
    };

    private Border Quote(Doc.Blockquote quote)
    {
        var border = new Border { BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 0, 0, 0), Child = Stack(quote.Blocks) };
        _ = border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("ControlStrongStrokeColorDefaultBrush"));
        return border;
    }

    private StackPanel List(Doc.ListBlock list)
    {
        var panel = new StackPanel { Spacing = 4 };
        for (var i = 0; i < list.Items.Length; i++)
        {
            var marker = list.Ordered ? string.Create(CultureInfo.CurrentCulture, $"{i + 1}.") : "\u2022";
            var row = new DockPanel();
            var bullet = new TextBlock { Text = marker, MinWidth = 24, Margin = new Thickness(8, 0, 4, 0) };
            DockPanel.SetDock(bullet, Dock.Left);
            row.Children.Add(bullet);
            row.Children.Add(Stack(list.Items[i].Blocks));
            panel.Children.Add(row);
        }

        return panel;
    }

    private StackPanel Stack(IEnumerable<Doc.Block> blocks)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var block in blocks)
        {
            panel.Children.Add(Block(block));
        }

        return panel;
    }

    private SelectableTextBlock Text(IEnumerable<Doc.Inline> inlines, double? size = null, FontWeight? weight = null)
    {
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Inlines = [] };
        if (size is { } fontSize)
        {
            text.FontSize = fontSize;
        }

        if (weight is { } fontWeight)
        {
            text.FontWeight = fontWeight;
        }

        Add(text.Inlines, inlines);
        return text;
    }

    private void Add(InlineCollection target, IEnumerable<Doc.Inline> inlines)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case Doc.Text text:
                    target.Add(new Run(text.Value));
                    break;
                case Doc.Bold bold:
                    target.Add(Span(new Bold(), bold.Inlines));
                    break;
                case Doc.Italic italic:
                    target.Add(Span(new Italic(), italic.Inlines));
                    break;
                case Doc.Code code:
                    target.Add(new Run(code.Text) { FontFamily = FontFamily.Parse("monospace") });
                    break;
                case Doc.LineBreak:
                    target.Add(new LineBreak());
                    break;
                case Doc.Link link when PostingDetailContent.IsWeb(link.Href):
                    target.Add(new InlineUIContainer(LinkButton(link)));
                    break;
                case Doc.Link link:
                    Add(target, link.Inlines);
                    break;
            }
        }
    }

    private Span Span(Span span, IEnumerable<Doc.Inline> inlines)
    {
        Add(span.Inlines, inlines);
        return span;
    }

    // Never NavigateUri: the command shows the address and asks before anything opens.
    private HyperlinkButton LinkButton(Doc.Link link)
    {
        var text = Plain(link.Inlines);
        var button = new HyperlinkButton
        {
            Content = text,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Bottom,
            Command = OpenLink,
            CommandParameter = link.Href,
        };
        ToolTip.SetTip(button, link.Href.OriginalString);
        AutomationProperties.SetName(button, $"Link: {text}");
        return button;
    }

    private static string Plain(IEnumerable<Doc.Inline> inlines) => string.Concat(inlines.Select(inline => inline switch
    {
        Doc.Text text => text.Value,
        Doc.Code code => code.Text,
        Doc.Bold bold => Plain(bold.Inlines),
        Doc.Italic italic => Plain(italic.Inlines),
        Doc.Link link => Plain(link.Inlines),
        _ => " ",
    }));
}
