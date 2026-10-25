using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Revbro.Core.Agent;
using Revbro.Core.AI;

namespace Revbro.ViewModels.Panels.Chat;

public partial class ChatSessionViewModel : ObservableObject
{
    public ObservableCollection<ChatMessage> Messages { get; } = [];
    public bool HasMessages => Messages.Count > 0;
    public bool NoMessagesShown => !HasMessages;
    public IRelayCommand SendCommand { get; }
    public ObservableCollection<string> Models { get; } =
    [
        "gemma4:31b-cloud",
        "llama:latest",
        "nemotron-3-super:cloud"
    ];
    
    private readonly AiClient _ai;
    public AiClient Client => _ai;
    private bool _waitingForResponse;


    [ObservableProperty]
    private string _inputText = string.Empty;
    [ObservableProperty]
    private string? _selectedModel;

    public ChatSessionViewModel(AiClient ai)
    {
        _ai = ai;
        _ai.ActivityReported += OnAiActivity;
        Messages.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasMessages));
            OnPropertyChanged(nameof(NoMessagesShown));
        };
        SendCommand = new RelayCommand(() => _ = SendAsync(), () => !string.IsNullOrWhiteSpace(InputText));
        SendCommand.NotifyCanExecuteChanged();
    }

    private void OnAiActivity(AiClient.AiActivity activity)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_waitingForResponse)
            {
                var existing = Messages.LastOrDefault(message => message.IsActivity && message.ActivityId == activity.Id);
                if (existing is not null)
                {
                    existing.ActivityDetails = activity.Details;
                    existing.OnActivityUpdated();
                }
                else
                {
                    Messages.Add(new ChatMessage
                    {
                        Text = activity.ToolName,
                        ActivityId = activity.Id,
                        ActivityDetails = activity.Details,
                        IsUser = false,
                        IsActivity = true,
                        Timestamp = DateTime.Now
                    });
                }
            }
        });
    }

    private async Task SendAsync()
    {
        var text = InputText?.Trim();
        if (string.IsNullOrWhiteSpace(text) || _waitingForResponse) return;

        // add user message to UI
        Messages.Add(new ChatMessage { Text = text, IsUser = true, Timestamp = DateTime.Now });
        InputText = string.Empty;

        if (!_ai.IsConfigured || !_ai.IsEnabled)
        {
            Messages.Add(new ChatMessage { Text = "[LLM not configured or disabled]", IsUser = false, Timestamp = DateTime.Now });
            return;
        }

        // show placeholder
        Messages.Add(new ChatMessage { Text = "Thinking...", IsUser = false, Timestamp = DateTime.Now });

        try
        {
            _waitingForResponse = true;

            // Build conversation from existing messages (exclude placeholder)
            var convo = Messages
                .Where(m => m.Text != "Thinking...")
                .Select(m => (role: m.IsUser ? "user" : "assistant", content: m.Text))
                .ToList();

            var response = await _ai.Chat(convo);

            // remove Thinking... placeholder
            var thinking = Messages.LastOrDefault(m => m.Text == "Thinking...");
            if (thinking != null) Messages.Remove(thinking);

            Messages.Add(new ChatMessage { Text = response, IsUser = false, Timestamp = DateTime.Now });
        }
        catch (Exception ex)
        {
            Messages.Add(new ChatMessage { Text = "[LLM Error] " + ex.Message, IsUser = false, Timestamp = DateTime.Now });
        }
        finally
        {
            _waitingForResponse = false;
        }
    }

    partial void OnInputTextChanged(string value)
    {
        SendCommand?.NotifyCanExecuteChanged();
    }

    partial void OnSelectedModelChanged(string? value)
    {
        _ai.Model = value ?? string.Empty;
    }

    public void SetModels(IEnumerable<string> models)
    {
        Models.Clear();
        foreach (var model in models)
            Models.Add(model);

        if (SelectedModel is null || !Models.Contains(SelectedModel))
            SelectedModel = Models.FirstOrDefault();
    }
}

public class ChatMessage : ObservableObject
{
    public string Text { get; set; } = string.Empty;
    public bool IsUser { get; set; }
    public DateTime Timestamp { get; set; }
    public string Role => IsUser ? "You" : "AI";
    public bool IsActivity { get; set; }
    public string ActivityDetails { get; set; } = string.Empty;
    public string ActivityId { get; set; } = string.Empty;
    private bool _isActivityExpanded;
    public bool IsActivityExpanded
    {
        get => _isActivityExpanded;
        set => SetProperty(ref _isActivityExpanded, value);
    }

    public void OnActivityUpdated() => OnPropertyChanged(nameof(ActivityDetails));
}
