using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JobRadar.App.ViewModels;

namespace JobRadar.App.Views;

/// <summary>Keeps keyboard focus where it was across a save, and scrolls to the problems when a save is rejected.</summary>
public sealed partial class ProfileView : UserControl
{
    private readonly SaveFocus _focus;
    private ProfileViewModel? _model;

    public ProfileView()
    {
        InitializeComponent();
        _focus = new(this);
        SuggestionList.AddHandler(Button.ClickEvent, OnSuggestionAdded);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_model is { } old)
        {
            old.PropertyChanged -= OnModelChanged;
        }

        _model = DataContext as ProfileViewModel;
        if (_model is { } model)
        {
            model.PropertyChanged += OnModelChanged;
        }

        base.OnDataContextChanged(e);
    }

    // A suggestion goes away once it's added, so focus moves to the one that takes its place, or to the titles after the last.
    private void OnSuggestionAdded(object? sender, RoutedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ContentPresenter>() is not { } container)
        {
            return;
        }

        var at = SuggestionList.IndexFromContainer(container);
        Dispatcher.UIThread.Post(() =>
        {
            var next = (InputElement?)SuggestionList.ContainerFromIndex(at)?.FindDescendantOfType<Button>() ?? TitlesBox;
            next.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Background);
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProfileViewModel.Problems))
        {
            Dispatcher.UIThread.Post(() => ProblemList.BringIntoView(), DispatcherPriority.Background);
        }
        else if (e.PropertyName == nameof(ProfileViewModel.IsSaving) && _model is { } model)
        {
            _focus.SavingChanged(model.IsSaving);
        }
    }
}
