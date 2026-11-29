using Avalonia.Controls;
using Avalonia.Interactivity;
using RevZ.ViewModels.Settings;

namespace RevZ.Views;

/// <summary>
/// Settings view. Application state and persistence are owned by
/// <see cref="SettingsViewModel"/>; this class only handles focus and view navigation.
/// </summary>
public partial class SettingsView : UserControl
{
    private readonly SettingsViewModel _viewModel;

    public SettingsView()
        : this(new SettingsViewModel())
    {
    }

    public SettingsView(SettingsViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
    }

    public void FocusInitialControl() => NavAppearance.Focus();

    private void NavAppearance_OnClick(object? sender, RoutedEventArgs e)
    {
        _viewModel.SelectAppearance();
        NavAppearance.Classes.Set("selected", true);
        NavAi.Classes.Set("selected", false);
    }

    private void NavAi_OnClick(object? sender, RoutedEventArgs e)
    {
        _viewModel.SelectAi();
        NavAppearance.Classes.Set("selected", false);
        NavAi.Classes.Set("selected", true);
    }

    private void AddCompatible_OnClick(object? sender, RoutedEventArgs e)
        => _viewModel.AddCompatibleProvider();

    private void RemoveProvider_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiProviderSettingsViewModel provider })
            _viewModel.RemoveProvider(provider);
    }
}
