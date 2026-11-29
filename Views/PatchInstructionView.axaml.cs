using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using RevZ.Core.Patching;

namespace RevZ.Views;

public partial class PatchInstructionView : UserControl
{
    private readonly InstructionPatcher? _patcher;
    private byte[]? _replacement;

    public event EventHandler? CancelRequested;
    public event EventHandler<InstructionPatchBytesEventArgs>? ApplyRequested;

    public PatchInstructionView()
    {
        InitializeComponent();
    }

    public PatchInstructionView(InstructionPatcher patcher) : this()
    {
        _patcher = patcher;
        LocationLabel.Text = $"0x{patcher.Address:X8}";
        OriginalInstructionLabel.Text = patcher.OriginalInstruction;
        OriginalBytesLabel.Text = patcher.OriginalBytes;
        AssemblyInput.Text = patcher.OriginalInstruction;
    }

    public void FocusInput()
    {
        AssemblyInput.Focus();
        AssemblyInput.SelectAll();
    }

    private void AssemblyInput_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_patcher is null)
            return;

        _replacement = null;
        ApplyPatchButton.IsEnabled = false;
        EncodedBytesLabel.Text = "—";
        ByteCountLabel.Text = $"— / {_patcher.Length} bytes";
        ValidationLabel.IsVisible = false;

        try
        {
            if (string.Equals(AssemblyInput.Text?.Trim(), _patcher.OriginalInstruction, StringComparison.OrdinalIgnoreCase))
            {
                EncodedBytesLabel.Text = _patcher.OriginalBytes;
                ByteCountLabel.Text = $"{_patcher.Length} / {_patcher.Length} bytes";
                return;
            }

            var bytes = _patcher.Assemble(AssemblyInput.Text ?? string.Empty);
            EncodedBytesLabel.Text = BitConverter.ToString(bytes).Replace('-', ' ');
            ByteCountLabel.Text = $"{bytes.Length} / {_patcher.Length} bytes";
            _patcher.Preview(bytes);

            if (bytes.AsSpan().SequenceEqual(_patcher.ParseBytes(_patcher.OriginalBytes)))
                return;

            _replacement = bytes;
            ApplyPatchButton.IsEnabled = true;
        }
        catch (ArgumentException exception)
        {
            ValidationLabel.Text = exception.Message;
            ValidationLabel.IsVisible = true;
        }
    }

    private void ApplyPatch_Click(object? sender, RoutedEventArgs e)
    {
        if (_replacement is not null)
            ApplyRequested?.Invoke(this, new InstructionPatchBytesEventArgs(_replacement));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => CancelRequested?.Invoke(this, EventArgs.Empty);
}

public sealed class InstructionPatchBytesEventArgs(byte[] bytes) : EventArgs
{
    public byte[] Bytes { get; } = bytes;
}
