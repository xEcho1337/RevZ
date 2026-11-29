using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using RevZ.ViewModels.Settings;

namespace RevZ.Views;

/// <summary>
/// Settings view. Application state and persistence are owned by
/// <see cref="SettingsViewModel"/>; this class only handles focus, view navigation
/// and platform dialogs (theme import).
/// </summary>
public partial class SettingsView : UserControl
{
    private readonly SettingsViewModel _viewModel;
    private bool _importing;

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

    private void DecreaseTextSize_OnClick(object? sender, RoutedEventArgs e)
        => _viewModel.DecreaseTextSize();

    private void IncreaseTextSize_OnClick(object? sender, RoutedEventArgs e)
        => _viewModel.IncreaseTextSize();

    private void DecreaseDecompilerTextSize_OnClick(object? sender, RoutedEventArgs e)
        => _viewModel.DecreaseDecompilerTextSize();

    private void IncreaseDecompilerTextSize_OnClick(object? sender, RoutedEventArgs e)
        => _viewModel.IncreaseDecompilerTextSize();

    private async void UploadUiTheme_OnUploadRequested(object? sender, RoutedEventArgs e)
        => await ImportThemeAsync(ThemeMenuKind.Ui);

    private async void UploadSyntaxTheme_OnUploadRequested(object? sender, RoutedEventArgs e)
        => await ImportThemeAsync(ThemeMenuKind.Syntax);

    private async Task ImportThemeAsync(ThemeMenuKind kind)
    {
        if (_importing || TopLevel.GetTopLevel(this) is not Window owner)
            return;

        _importing = true;
        try
        {
            var theme = await ThemeImport.PickAndImportAsync(owner);

            if (theme is null)
                return;

            if (kind == ThemeMenuKind.Ui)
                _viewModel.ApplyImportedUiTheme(theme);
            else
                _viewModel.ApplyImportedSyntaxTheme(theme);
        }
        finally
        {
            _importing = false;
            Focus();
        }
    }

    private void AddCompatible_OnClick(object? sender, RoutedEventArgs e)
        => _viewModel.AddCompatibleProvider();

    private void RemoveProvider_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiProviderSettingsViewModel provider })
            _viewModel.RemoveProvider(provider);
    }
}