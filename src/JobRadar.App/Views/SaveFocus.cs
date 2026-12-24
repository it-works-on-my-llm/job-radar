using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace JobRadar.App.Views;

/// <summary>
/// Puts keyboard focus back on the control that started a save on <paramref name="page"/>, as the controls are off
/// while it runs. Call it as the page's view model starts and ends a save, before its commands turn the buttons off.
/// </summary>
internal sealed class SaveFocus(Control page)
{
    private IInputElement? _focused;

    public void SavingChanged(bool saving)
    {
        if (saving)
        {
            _focused = page.IsKeyboardFocusWithin ? TopLevel.GetTopLevel(page)?.FocusManager?.GetFocusedElement() : null;
        }
        else if (_focused is { } focused)
        {
            _focused = null;
            Dispatcher.UIThread.Post(() =>
            {
                // Focus that has gone somewhere else meanwhile stays there.
                if (TopLevel.GetTopLevel(page)?.FocusManager is { } manager && manager.GetFocusedElement() is null)
                {
                    focused.Focus(NavigationMethod.Tab);
                }
            });
        }
    }
}
