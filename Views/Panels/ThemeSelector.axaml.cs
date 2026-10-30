using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using RevZ.Theme;

namespace RevZ.Views.Panels;

public partial class ThemeSelector : OptionSelector
{
    public static readonly StyledProperty<string> PlaceholderProperty =
        AvaloniaProperty.Register<ThemeSelector, string>(nameof(Placeholder), "Choose a theme");

    public string Placeholder
    {
        get => GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    public ThemeSelector()
    {
        InitializeComponent();
        ThemePopup.PlacementTarget = SelectorButton;
        ThemeList.ItemTemplate = new FuncDataTemplate<object>((item, _) =>
            new TextBlock { Text = GetDisplayText(item) });
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemsSourceProperty)
            ThemeList.ItemsSource = ItemsSource;
        else if (change.Property == SelectedItemProperty || change.Property == PlaceholderProperty)
            SelectedThemeText.Text = GetDisplayText(SelectedItem);
    }

    private void TogglePopup(object? sender, RoutedEventArgs e)
    {
        ThemeList.ItemsSource = ItemsSource;
        ThemeList.SelectedItem = SelectedItem;
        ThemePopup.IsOpen = !ThemePopup.IsOpen;
    }

    private void SelectTheme(object? sender, SelectionChangedEventArgs e)
    {
        if (ThemeList.SelectedItem is null)
            return;

        SelectedItem = ThemeList.SelectedItem;
        ThemePopup.IsOpen = false;
    }

    private string GetDisplayText(object? item)
        => item is ThemeDefinition theme ? theme.Name : item?.ToString() ?? Placeholder;
}
