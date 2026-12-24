using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using JobRadar.App.ViewModels;

namespace JobRadar.App.Views;

/// <summary>
/// Keys are command bindings in the XAML, except what moves focus, which is the view's job: Ctrl+F, Escape, Ctrl+Tab and
/// Ctrl+Shift+Tab between the tabs, keeping focus in the list when a reload replaces its rows and on the
/// Save and Dismiss buttons while their posting stays, and moving it on from the banner once a press there hides it.
/// </summary>
public sealed partial class MainWindow : Window
{
    private bool _listHasFocus;

    public MainWindow()
    {
        InitializeComponent();

        // Focus moving anywhere else clears this; a reload taking away the focused row doesn't, as nothing gets focus.
        GotFocus += (_, e) => _listHasFocus = e.Source is Visual source && (source == PostingList || PostingList.IsVisualAncestorOf(source));
        PostingList.SelectionChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_listHasFocus && !PostingList.IsKeyboardFocusWithin)
            {
                FocusList();
            }
        });

        // The banner hides with the button that was pressed: Show goes on to the Curated switch above
        // the list, as focusing a row would select it and mark it seen; Dismiss to the tab on show. Background runs after
        // layout, which a tab just opened needs before anything on it can take focus.
        ShowCuratedButton.Click += (_, _) => Dispatcher.UIThread.Post(() => CuratedButton.Focus(NavigationMethod.Tab), DispatcherPriority.Background);
        DismissCuratedButton.Click += (_, _) => Dispatcher.UIThread.Post(() => (Tabs.SelectedItem as TabItem)?.Focus(NavigationMethod.Tab), DispatcherPriority.Background);
        // The card's buttons go away with it too: one leads to the first field, the other to the tab on show.
        SetUpProfileButton.Click += (_, _) => Dispatcher.UIThread.Post(() => ProfilePage.TitlesBox.Focus(NavigationMethod.Tab), DispatcherPriority.Background);
        NotNowButton.Click += (_, _) => Dispatcher.UIThread.Post(() => PostingsTab.Focus(NavigationMethod.Tab), DispatcherPriority.Background);
        SaveButton.Click += (_, _) => KeepFocusAfter(SaveButton, list => list.ToggleSaveCommand);
        DismissButton.Click += (_, _) => KeepFocusAfter(DismissButton, list => list.DismissCommand);
    }

    // The button is off while its command runs, which takes its focus. Click comes before the command starts, so this is
    // posted to wait for it. Then focus returns to the button while the same posting is selected, or goes to the list,
    // unless it has moved elsewhere meanwhile.
    private void KeepFocusAfter(Button button, Func<PostingListViewModel, IAsyncRelayCommand> command)
    {
        if ((DataContext as MainWindowViewModel)?.Current is not { Selected.Id: var id } list)
        {
            return;
        }

        Dispatcher.UIThread.Post(async () =>
        {
            await (command(list).ExecutionTask ?? Task.CompletedTask);
            if (FocusManager.GetFocusedElement() is { } focused && focused != button && focused != this)
            {
                return;
            }

            var stayed = list.Selected?.Id == id && button.Focus(NavigationMethod.Tab);
            if (!stayed && !FocusList())
            {
                // An empty list can't take focus, so it goes to the switch above it.
                (AllButton.IsChecked == true ? AllButton : CuratedButton).Focus(NavigationMethod.Tab);
            }
        });
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift))
        {
            var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? Tabs.ItemCount - 1 : 1;
            Tabs.SelectedIndex = (Tabs.SelectedIndex + step) % Tabs.ItemCount;
            e.Handled = true;
        }
        else if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = SearchBox.Focus(NavigationMethod.Tab);
        }
        else if (e.Key == Key.Escape && SearchBox.IsFocused)
        {
            e.Handled = FocusList();
        }

        base.OnKeyDown(e);
    }

    // Focuses the selected row, scrolled into view so it has a container, or the list itself when nothing is selected.
    private bool FocusList()
    {
        if (PostingList.SelectedItem is { } item)
        {
            PostingList.ScrollIntoView(item);
            if (PostingList.ContainerFromItem(item) is { } row)
            {
                return row.Focus(NavigationMethod.Tab);
            }
        }

        return PostingList.Focus(NavigationMethod.Tab);
    }
}
