using System;
using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Revbro.ViewModels.Panels.Chat;

namespace Revbro.Views.Panels;

public partial class AgentChatView : UserControl
{
    public AgentChatView()
    {
        InitializeComponent();

        InputBox.AddHandler(InputElement.KeyDownEvent, InputBox_OnKeyDown, RoutingStrategies.Tunnel);

        DataContextChanged += ChatToolView_DataContextChanged;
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

        SendMessage();
    }

    private void SendMessage(object? sender, RoutedEventArgs e) => SendMessage();

    private void ToggleToolActivity(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ChatMessage activity })
            activity.IsActivityExpanded = !activity.IsActivityExpanded;
    }

    private void SendMessage()
    {
        var vm = InputBox.DataContext as ChatToolViewModel ?? DataContext as ChatToolViewModel;
        if (vm is null)
            return;
        
        if (!string.IsNullOrWhiteSpace(vm.ViewModel.InputText))
            vm.ViewModel.SendCommand.Execute(null);
    }
}
