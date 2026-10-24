using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Revbro.Core.Llm;

namespace Revbro.ViewModels.Panels.Chat;

public partial class ChatSessionViewModel : ObservableObject
{
    public ObservableCollection<ChatMessage> Messages { get; } = [];
    public IRelayCommand SendCommand { get; }
    public ObservableCollection<string> Models { get; } =
    [
        "gemma4:31b-cloud",
        "llama:latest",
        "nemotron-3-super:cloud"
    ];
    
    private readonly LlmClient _llm;
    public LlmClient Client => _llm;
    private bool _waitingForResponse;


    [ObservableProperty]
    private string _inputText = string.Empty;
    [ObservableProperty]
    private string? _selectedModel;

    public ChatSessionViewModel(LlmClient llm)
    {
        _llm = llm;
        SendCommand = new RelayCommand(() => _ = SendAsync(), () => !string.IsNullOrWhiteSpace(InputText));
        SendCommand.NotifyCanExecuteChanged();
    }

    private async Task SendAsync()
    {
        var text = InputText?.Trim();
        if (string.IsNullOrWhiteSpace(text) || _waitingForResponse) return;

        // add user message to UI
        Messages.Add(new ChatMessage { Text = text, IsUser = true, Timestamp = DateTime.Now });
        InputText = string.Empty;

        if (!_llm.IsConfigured || !_llm.IsEnabled)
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

            var response = await _llm.Chat(convo);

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
        _llm.Model = value ?? string.Empty;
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

public class ChatMessage
{
    public string Text { get; set; } = string.Empty;
    public bool IsUser { get; set; }
    public DateTime Timestamp { get; set; }
    public string Role => IsUser ? "You" : "AI";
}
