using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using JobRadar.App.ViewModels;

namespace JobRadar.App.Views;

/// <summary>
/// Puts keyboard focus back on the button that started a save, which loses it while the buttons are off, and scrolls
/// to the problems when a save is rejected.
/// </summary>
public sealed partial class SettingsView : UserControl
{
    private SettingsViewModel? _model;
    private IInputElement? _focused;

    public SettingsView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_model is { } old)
        {
            old.PropertyChanged -= OnModelChanged;
        }

        _model = DataContext as SettingsViewModel;
        if (_model is { } model)
        {
            model.PropertyChanged += OnModelChanged;
        }

        base.OnDataContextChanged(e);
    }

    // Raised before the commands turn the buttons off, so the button still has focus when a save starts.
    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.Problems))
        {
            Dispatcher.UIThread.Post(() => ProblemList.BringIntoView(), DispatcherPriority.Background);
        }

        if (e.PropertyName != nameof(SettingsViewModel.IsSaving) || _model is not { } model)
        {
            return;
        }

        if (model.IsSaving)
        {
            _focused = IsKeyboardFocusWithin ? TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() : null;
        }
        else if (_focused is { } focused)
        {
            _focused = null;
            Dispatcher.UIThread.Post(() =>
            {
                // Focus that has gone somewhere else meanwhile stays there.
                if (TopLevel.GetTopLevel(this)?.FocusManager is { } manager && manager.GetFocusedElement() is null)
                {
                    focused.Focus(NavigationMethod.Tab);
                }
            });
        }
    }
}
