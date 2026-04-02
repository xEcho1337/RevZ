using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Revbrrr.ViewModels;
using Revbrrr.ViewModels.Panels;

namespace Revbrrr.Views.Panels;

public partial class ControlFlowGraphToolView : UserControl
{
    private bool _isPanning;
    private Point _panStart;
    private Vector _scrollStart;

    public ControlFlowGraphToolView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (DataContext is null)
        {
            if (VisualRoot is Window window &&
                window.DataContext is ReversingViewModel vm &&
                vm.ControlFlowGraphTool != null)
            {
                DataContext = vm.ControlFlowGraphTool;
            }
        }

        if (DataContext is ControlFlowGraphToolViewModel cfg && cfg.Nodes.Count == 0)
        {
            cfg.LoadDemoGraph();
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (GraphScroll is null) return;
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _isPanning = true;
            _panStart = e.GetPosition(this);
            _scrollStart = GraphScroll.Offset;
            GraphScroll.Cursor = new Cursor(StandardCursorType.SizeAll);
            e.Pointer.Capture(this);
        }
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isPanning) return;
        _isPanning = false;
        if (GraphScroll != null)
            GraphScroll.Cursor = new Cursor(StandardCursorType.Arrow);
        e.Pointer.Capture(null);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isPanning || GraphScroll is null) return;
        var pos = e.GetPosition(this);
        var delta = _panStart - pos;
        GraphScroll.Offset = new Vector(
            Math.Max(0, _scrollStart.X + delta.X),
            Math.Max(0, _scrollStart.Y + delta.Y));
    }
}
