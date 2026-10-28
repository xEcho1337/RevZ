using System.Collections;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using RevZ.Theme;

namespace RevZ.Views.Panels;

public partial class ThemeSelector : UserControl
{
    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty =
        AvaloniaProperty.Register<ThemeSelector, IEnumerable?>(nameof(ItemsSource));
    public static readonly StyledProperty<ThemeDefinition?> SelectedItemProperty =
        AvaloniaProperty.Register<ThemeSelector, ThemeDefinition?>(nameof(SelectedItem), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public IEnumerable? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public ThemeDefinition? SelectedItem
    {
        get => GetValue(SelectedItemProperty);
        set => SetValue(SelectedItemProperty, value);
    }

    public ThemeSelector()
    {
        InitializeComponent();
        ThemePopup.PlacementTarget = SelectorButton;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemsSourceProperty)
            ThemeList.ItemsSource = ItemsSource;
        else if (change.Property == SelectedItemProperty)
            SelectedThemeText.Text = SelectedItem?.Name ?? "Choose a theme";
    }

    private void TogglePopup(object? sender, RoutedEventArgs e)
    {
        ThemeList.ItemsSource = ItemsSource;
        ThemeList.SelectedItem = SelectedItem;
        ThemePopup.IsOpen = !ThemePopup.IsOpen;
    }

    private void SelectTheme(object? sender, SelectionChangedEventArgs e)
    {
        if (ThemeList.SelectedItem is not ThemeDefinition theme)
            return;

        SelectedItem = theme;
        ThemePopup.IsOpen = false;
    }
}
