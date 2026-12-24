using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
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
