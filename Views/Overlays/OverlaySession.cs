using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;

namespace RevZ.Views.Overlays;

public sealed class OverlaySession
{
    private readonly OverlayHost _host;
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Grid Layer { get; }
    internal OverlayOptions Options { get; }
    internal IInputElement? PreviousFocus { get; set; }
    public Control Content { get; }
    public bool IsOpen { get; private set; } = true;
    public Task Completion => _completion.Task;
    public event EventHandler? Closed;

    internal OverlaySession(OverlayHost host, Grid layer, Control content, OverlayOptions options, IInputElement? previousFocus)
    {
        _host = host;
        Layer = layer;
        Content = content;
        Options = options;
        PreviousFocus = previousFocus;
    }

    public void Close() => _host.Close(this);

    internal void Complete()
    {
        IsOpen = false;
        _completion.TrySetResult();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    internal void RequestDismiss()
    {
        if (!Options.CanDismiss)
            return;

        if (Options.Dismiss is { } dismiss)
            dismiss();
        else
            Close();
    }
}
