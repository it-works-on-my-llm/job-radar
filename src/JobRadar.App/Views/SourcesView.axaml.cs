using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JobRadar.App.ViewModels;

namespace JobRadar.App.Views;

/// <summary>Keeps keyboard focus on the same board, and the same control in its row, when a reload replaces the rows.</summary>
public sealed partial class SourcesView : UserControl
{
    // The board whose row has focus and the button in it that does, if one does; null when focus is outside the list.
    private (long Id, Type? Button)? _focused;
    private TopLevel? _top;

    public SourcesView()
    {
        InitializeComponent();
        BoardList.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemsSourceProperty && _focused is not null)
            {
                Dispatcher.UIThread.Post(RestoreFocus);
            }
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this);
        _top?.AddHandler(GotFocusEvent, OnFocusMoved);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _top?.RemoveHandler(GotFocusEvent, OnFocusMoved);
        (_top, _focused) = (null, null);
        base.OnDetachedFromVisualTree(e);
    }

    // Focus moving anywhere else clears this; a reload taking away the focused row doesn't, as nothing gets focus.
    private void OnFocusMoved(object? sender, RoutedEventArgs e)
    {
        _focused = e.Source is Visual source && BoardList.IsVisualAncestorOf(source)
            && source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is BoardRowViewModel row
            ? (row.Id, source.FindAncestorOfType<Button>(includeSelf: true)?.GetType())
            : null;
    }

    // Focuses the same button in the board's new row, or the row itself when that button is off now or wasn't the one.
    private void RestoreFocus()
    {
        if (_focused is not { } focused || BoardList.IsKeyboardFocusWithin
            || BoardList.Items.OfType<BoardRowViewModel>().FirstOrDefault(r => r.Id == focused.Id) is not { } item)
        {
            return;
        }

        BoardList.ScrollIntoView(item);
        if (BoardList.ContainerFromItem(item) is { } row
            && row.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.GetType() == focused.Button)?.Focus(NavigationMethod.Tab) != true)
        {
            row.Focus(NavigationMethod.Tab);
        }
    }
}
