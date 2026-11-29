using System;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RevZ.Views;

public enum PendingPatchChoice
{
    Cancel,
    Discard,
    Export
}

public sealed class PendingPatchChoiceEventArgs(PendingPatchChoice choice) : EventArgs
{
    public PendingPatchChoice Choice { get; } = choice;
}

public partial class PendingPatchesView : UserControl
{
    public event EventHandler<PendingPatchChoiceEventArgs>? ChoiceRequested;

    public PendingPatchesView() => InitializeComponent();

    public void FocusInitialControl() => CancelButton.Focus();

    private void Cancel_Click(object? sender, RoutedEventArgs args) => Choose(PendingPatchChoice.Cancel);

    private void Discard_Click(object? sender, RoutedEventArgs args) => Choose(PendingPatchChoice.Discard);

    private void Export_Click(object? sender, RoutedEventArgs args) => Choose(PendingPatchChoice.Export);

    private void Choose(PendingPatchChoice choice) => ChoiceRequested?.Invoke(this, new PendingPatchChoiceEventArgs(choice));
}
