using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace RevZ.Views.Overlays;

/// <summary>Hosts modal content inside a window, including nested views and queued errors.</summary>
public sealed class OverlayHost : Panel
{
    private readonly List<OverlaySession> _sessions = [];
    private readonly Queue<(string Title, string Message, TaskCompletionSource Completion)> _errors = [];
    private OverlaySession? _errorSession;
    private bool _closing;
    private bool _detached;
    private TopLevel? _owner;
    private bool _redirectingFocus;

    public bool HasOverlays => _sessions.Count > 0;
    public event EventHandler? StateChanged;

    public OverlayHost() => IsVisible = false;

    public OverlaySession Show(Control content, OverlayOptions? options = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_detached || _closing)
            throw new InvalidOperationException("The overlay host is closing or detached from its window.");
        ArgumentNullException.ThrowIfNull(content);
        if (content.Parent != null)
            throw new ArgumentException("Overlay content already belongs to a control.", nameof(content));

        options ??= new OverlayOptions();
        var layer = new Grid { Focusable = true };
        KeyboardNavigation.SetTabNavigation(layer, KeyboardNavigationMode.Cycle);
        var backdrop = new Border { Background = new SolidColorBrush(Colors.Black, options.BackdropOpacity) };
        var surface = new Border
        {
            Classes = { "overlay-surface" },
            Margin = options.Margin,
            Padding = options.Padding,
            MaxWidth = options.MaxWidth,
            MaxHeight = options.MaxHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = options.VerticalAlignment,
            BorderThickness = new Thickness(1),
            CornerRadius = options.CornerRadius,
            ClipToBounds = true,
            BoxShadow = BoxShadows.Parse("0 16 60 0 #66000000"),
            Child = content
        };
        surface.Bind(Border.BackgroundProperty, new DynamicResourceExtension(options.BackgroundResource));
        surface.Bind(Border.BorderBrushProperty, new DynamicResourceExtension(options.BorderResource));
        layer.Children.Add(backdrop);
        layer.Children.Add(surface);

        var session = new OverlaySession(this, layer, content, options, TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement());
        backdrop.PointerPressed += (_, e) =>
        {
            if (options.DismissOnBackdrop && e.GetCurrentPoint(backdrop).Properties.IsLeftButtonPressed)
                session.RequestDismiss();
            e.Handled = true;
        };
        layer.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                session.RequestDismiss();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && options.Accept != null)
            {
                options.Accept();
                e.Handled = true;
            }
        };

        _sessions.Add(session);
        Children.Add(layer);
        IsVisible = true;
        UpdateLayers();
        StateChanged?.Invoke(this, EventArgs.Empty);
        Focus(session);
        Dispatcher.UIThread.Post(() => Focus(session), DispatcherPriority.Loaded);
        return session;
    }

    public Task ShowErrorAsync(string title, string message)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_detached || _closing)
            return Task.CompletedTask;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _errors.Enqueue((title, message, completion));
        ShowNextError();
        return completion.Task;
    }

    private void ShowNextError()
    {
        if (_closing || _errorSession != null || !_errors.TryDequeue(out var request))
            return;

        var view = new ErrorDialogView(request.Title, request.Message);
        var session = Show(view, new OverlayOptions
        {
            MaxWidth = 480,
            MaxHeight = 560,
            BackgroundResource = "SurfaceElevated",
            DismissOnBackdrop = false,
            FocusInitialControl = view.FocusInitialControl
        });
        _errorSession = session;
        view.CloseRequested += (_, _) => session.Close();
        session.Closed += (_, _) =>
        {
            _errorSession = null;
            request.Completion.TrySetResult();
            ShowNextError();
        };
    }

    internal void Close(OverlaySession session)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_sessions.Contains(session))
            return;

        var wasTop = ReferenceEquals(_sessions[^1], session);
        // An operation can finish behind an error. Do not restore focus into its removed surface.
        foreach (var later in _sessions)
            if (later.PreviousFocus is Visual previous
                && (ReferenceEquals(session.Layer, previous) || session.Layer.IsVisualAncestorOf(previous)))
                later.PreviousFocus = session.PreviousFocus;

        _sessions.Remove(session);
        Children.Remove(session.Layer);
        if (session.Content.Parent is Border surface)
            surface.Child = null;
        IsVisible = HasOverlays;
        UpdateLayers();
        StateChanged?.Invoke(this, EventArgs.Empty);
        if (wasTop && !_closing)
        {
            if (session.PreviousFocus is InputElement { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } previous)
                previous.Focus();
            else if (HasOverlays)
                Focus(_sessions[^1]);
        }
        session.Complete();
    }

    public void CloseAll()
    {
        Dispatcher.UIThread.VerifyAccess();
        _closing = true;
        try
        {
            while (_errors.TryDequeue(out var error))
                error.Completion.TrySetResult();
            foreach (var session in _sessions.AsEnumerable().Reverse().ToArray())
                Close(session);
        }
        finally
        {
            _closing = false;
        }
    }

    private void UpdateLayers()
    {
        for (var index = 0; index < _sessions.Count; index++)
        {
            var top = index == _sessions.Count - 1;
            _sessions[index].Layer.IsHitTestVisible = top;
        }
    }

    private void Focus(OverlaySession session)
    {
        if (!session.IsOpen || _sessions.Count == 0 || !ReferenceEquals(_sessions[^1], session))
            return;

        if (session.Options.FocusInitialControl is { } focus)
            focus();

        if (!ContainsFocus(session))
        {
            var initial = session.Content.Focusable ? session.Content : FocusManager.FindFirstFocusableElement(session.Content);
            if (initial?.Focus() != true)
                session.Layer.Focus();
        }
    }

    private bool ContainsFocus(OverlaySession session) =>
        _owner?.FocusManager?.GetFocusedElement() is Visual focused
        && (ReferenceEquals(focused, session.Layer) || session.Layer.IsVisualAncestorOf(focused));

    private void KeepFocusInOverlay(object? sender, FocusChangedEventArgs e)
    {
        if (_redirectingFocus || !HasOverlays || e.Source is not Visual source
            || TopLevel.GetTopLevel(source) != _owner
            || ReferenceEquals(source, _sessions[^1].Layer) || _sessions[^1].Layer.IsVisualAncestorOf(source))
            return;

        // Keep background controls enabled so their appearance does not change while modal.
        // Popup roots belong to their own focus scope and are left to the active overlay.
        _redirectingFocus = true;
        try
        {
            e.Handled = true;
            Focus(_sessions[^1]);
        }
        finally
        {
            _redirectingFocus = false;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _detached = false;
        base.OnAttachedToVisualTree(e);
        _owner = TopLevel.GetTopLevel(this);
        _owner?.AddHandler(GotFocusEvent, KeepFocusInOverlay, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _detached = true;
        CloseAll();
        _owner?.RemoveHandler(GotFocusEvent, KeepFocusInOverlay);
        _owner = null;
        base.OnDetachedFromVisualTree(e);
    }
}
