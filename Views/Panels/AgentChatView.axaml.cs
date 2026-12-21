using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RevZ.ViewModels.Panels.Chat;

namespace RevZ.Views.Panels;

public partial class AgentChatView : UserControl
{
    private readonly List<(Control Container, Path Arc)> _loadingSpinners = [];
    private readonly DispatcherTimer _loadingTimer;
    private double _loadingPhase;
    private DateTime _lastEscapeAt;

    public event EventHandler? CloseRequested;

    public AgentChatView()
    {
        InitializeComponent();

        _loadingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _loadingTimer.Tick += AnimateLoadingSpinners;

        InputBox.AddHandler(KeyDownEvent, InputBox_OnKeyDown, RoutingStrategies.Tunnel);
        TabsScroll.AddHandler(PointerWheelChangedEvent, TabsScroll_OnPointerWheelChanged, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnChatKeyDown, RoutingStrategies.Tunnel);
        
        DataContextChanged += ChatToolView_DataContextChanged;
    }

    private void LoadingSpinnerAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not Control container)
            return;

        var arc = (container as Panel)?.Children.OfType<Path>().FirstOrDefault()
               ?? (container as Path);

        if (arc == null)
            return;

        container.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        container.RenderTransform = new RotateTransform();
        _loadingSpinners.Add((container, arc));
        if (!_loadingTimer.IsEnabled)
            _loadingTimer.Start();
    }

    private void LoadingSpinnerDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control container)
            _loadingSpinners.RemoveAll(x => x.Container == container);

        if (_loadingSpinners.Count == 0)
            _loadingTimer.Stop();
    }

    private void AnimateLoadingSpinners(object? sender, EventArgs e)
    {
        _loadingPhase += 0.12;
        var dashOffset = (Math.Sin(_loadingPhase) + 1) * 7.5;

        foreach (var (container, arc) in _loadingSpinners.ToArray())
        {
            arc.StrokeDashOffset = dashOffset;
            if (container.RenderTransform is RotateTransform rotation)
                rotation.Angle = (rotation.Angle + 12) % 360;
        }
    }

    private void ChatToolView_DataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is ChatToolViewModel vm)
        {
            vm.ViewModel.Messages.CollectionChanged += Messages_CollectionChanged;
        }
    }

    private void Messages_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (MessagesPanel == null || MessagesScroll == null) return;
                var count = MessagesPanel.Items?.Count ?? 0;
                if (count == 0) return;

                var container = MessagesPanel.ContainerFromIndex(count - 1) as Control;
                container?.BringIntoView();
            }
            catch
            {
                // ignored
            }
        }, DispatcherPriority.Background);
    }

    private void InputBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        if ((e.KeyModifiers & KeyModifiers.Shift) != 0)
        {
            var caret = InputBox.CaretIndex;
            InputBox.Text = InputBox.Text.Insert(caret, Environment.NewLine);
            InputBox.CaretIndex = caret + Environment.NewLine.Length;
            e.Handled = true;
            return;
        }

        // Consume plain Enter before the TextBox can insert a line break.
        e.Handled = true;

        if (DataContext is ChatToolViewModel vm && vm.ViewModel.IsProcessing)
            return;

        SendMessage();
    }

    private void SendMessage(object? sender, RoutedEventArgs e) => SendMessage();

    private void SelectChatSession(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ChatToolViewModel vm
            || sender is not Control { Tag: ChatSessionViewModel session })
            return;

        if (e is PointerPressedEventArgs pointer
            && pointer.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed)
        {
            vm.CloseSession(session);
            e.Handled = true;
            return;
        }

        vm.SelectSession(session);
    }

    private void OpenNewChat()
    {
        if (DataContext is not ChatToolViewModel vm)
            return;

        vm.NewChat();
        ScrollToCurrentTab();
        InputBox.Focus();
    }

    private void CreateChat(object? sender, RoutedEventArgs e) => OpenNewChat();

    private void ClosePanel(object? sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }
    
    private void ScrollToCurrentTab()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (DataContext is not ChatToolViewModel vm) return;
            var index = vm.Sessions.ToList().FindIndex(s => s.IsCurrent);
            if (index < 0) return;
            TabsList.ContainerFromIndex(index)?.BringIntoView();
        }, DispatcherPriority.Background);
    }

    private void CloseChatSession(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ChatToolViewModel vm
            && sender is Button { Tag: ChatSessionViewModel session })
        {
            vm.CloseSession(session);
            e.Handled = true;
        }
    }

    private void ShowChatList(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ChatToolViewModel vm || sender is not Control target)
            return;

        var menu = new ContextMenu();
        foreach (var session in vm.Sessions)
        {
            var item = new MenuItem { Header = session.Title, Tag = session };
            item.Click += (_, _) =>
            {
                vm.SelectSession(session);
                ScrollToCurrentTab();
            };
            menu.Items.Add(item);
        }

        menu.Open(target);
    }

    private void ToggleToolActivity(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ToolCallChatMessage activity })
            activity.IsActivityExpanded = !activity.IsActivityExpanded;
    }

    private void ToggleWorking(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ThinkChatMessage working })
            working.IsExpanded = !working.IsExpanded;
    }

    private void SendMessage()
    {
        var vm = InputBox.DataContext as ChatToolViewModel ?? DataContext as ChatToolViewModel;
        if (vm is null)
            return;
        
        if (vm.ViewModel.IsProcessing)
        {
            vm.ViewModel.StopCommand.Execute(null);
            return;
        }

        if (!string.IsNullOrWhiteSpace(vm.ViewModel.InputText))
            vm.ViewModel.SendCommand.Execute(null);
    }
        
    private async void CopyMessage(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChatMessage message } button) return;
        var text = message.Text;
        if (string.IsNullOrEmpty(text)) return;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;

        try
        {
            await clipboard.SetTextAsync(text);
        }
        catch
        {
            return;
        }

        e.Handled = true;

        button.Classes.Add("copied");
        await Task.Delay(1000);
        button.Classes.Remove("copied");
    }
    
    private void TabsScroll_OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        var delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
        if (delta == 0)
            return;

        TabsScroll.Offset = TabsScroll.Offset.WithX(TabsScroll.Offset.X - delta * 40);
        e.Handled = true;
    }
    
    private void OnChatKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (DataContext is ChatToolViewModel chat && chat.ViewModel.IsProcessing)
            {
                var now = DateTime.UtcNow;
                if (now - _lastEscapeAt <= TimeSpan.FromMilliseconds(700))
                {
                    chat.ViewModel.StopCommand.Execute(null);
                    _lastEscapeAt = default;
                }
                else
                {
                    _lastEscapeAt = now;
                }

                e.Handled = true;
            }

            return;
        }

        _lastEscapeAt = default;

        if (e.Key == Key.Tab)
        {
            if (e.KeyModifiers == KeyModifiers.Control)
            {
                SwitchChat(+1);
                e.Handled = true;
            }
            else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
            {
                SwitchChat(-1);
                e.Handled = true;
            }
            return;
        }
        
        var commandModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.KeyModifiers != commandModifier)
            return;

        switch (e.Key)
        {
            case Key.W:
                CloseCurrentChat();
                break;
            case Key.T:
                OpenNewChat();
                break;
            default:
                return;
        }

        e.Handled = true;
    }
    
    private void SwitchChat(int direction)
    {
        if (DataContext is not ChatToolViewModel vm || vm.Sessions.Count < 2)
            return;

        var sessions = vm.Sessions.ToList();
        var index = sessions.FindIndex(s => s.IsCurrent);
        var next = (index + direction + sessions.Count) % sessions.Count;

        vm.SelectSession(sessions[next]);
        ScrollToCurrentTab();
    }

    private void CloseCurrentChat()
    {
        if (DataContext is not ChatToolViewModel vm) return;
        
        var current = vm.Sessions.FirstOrDefault(s => s.IsCurrent);
        if (current is null) return;

        vm.CloseSession(current);
        ScrollToCurrentTab();
    }
}
