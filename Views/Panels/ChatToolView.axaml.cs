using System;
using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Revbro.ViewModels.Panels.Chat;

namespace Revbro.Views.Panels;

public partial class ChatToolView : UserControl
{
    private ScrollViewer? _scroll;
    private ItemsControl? _items;
    private TextBox? _input;

    public ChatToolView()
    {
        InitializeComponent();

        DataContextChanged += ChatToolView_DataContextChanged;
        _scroll = this.FindControl<ScrollViewer>("MessagesScroll");
        _items = this.FindControl<ItemsControl>("MessagesPanel");
        _input = this.FindControl<TextBox>("InputBox");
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
        // Scroll to bottom when new item added
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (_items == null || _scroll == null) return;
                var count = _items.Items?.Count ?? 0;
                if (count == 0) return;

                var container = _items.ContainerFromIndex(count - 1) as Control;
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
        
        if (DataContext is not ChatToolViewModel vm) return;
        
        var text = vm.ViewModel.InputText?.Trim();
        
        if (string.IsNullOrWhiteSpace(text)) return;
        
        if (!vm.ViewModel.SendCommand.CanExecute(null)) return;
        
        vm.ViewModel.SendCommand.Execute(null);
        e.Handled = true;
    }
}