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
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Title => Messages.OfType<UserChatMessage>().FirstOrDefault()?.Text is { } text
        ? text.Length > 28 ? text[..28] + "…" : text
        : "New chat";

    private AssistantChatMessage? _thinkingMessage;
    
    public bool IsCurrent
    {
        get;
        set => SetProperty(ref field, value);
    }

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
    private DispatcherTimer? _thinkingTimer;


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
            OnPropertyChanged(nameof(Title));
        };
        SendCommand = new RelayCommand(() => _ = SendAsync(), () => !string.IsNullOrWhiteSpace(InputText));
        SendCommand.NotifyCanExecuteChanged();
    }

    private void OnAiActivity(AiActivity activity)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_waitingForResponse)
            {
                var existing = Messages.LastOrDefault(message => message is ToolCallChatMessage tool
                    && tool.ActivityId == activity.Id) as ToolCallChatMessage;
                if (existing is not null)
                {
                    existing.ActivityDetails = activity.Details;
                    existing.ActivityOutput = activity.Output;
                    existing.OnActivityUpdated();
                }
                else
                {
                    Messages.Add(new ToolCallChatMessage
                    {
                        ToolName = activity.ToolName,
                        ActivityId = activity.Id,
                        ActivityDetails = activity.Details,
                        ActivityOutput = activity.Output,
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
        Messages.Add(new UserChatMessage { Text = text, Timestamp = DateTime.Now });
        InputText = string.Empty;

        if (!_ai.IsConfigured || !_ai.IsEnabled)
        {
            Messages.Add(new AssistantChatMessage { Text = "[LLM not configured or disabled]", Timestamp = DateTime.Now });
            return;
        }

        // show placeholder
        _thinkingMessage = new AssistantChatMessage
        {
            Text = "Thinking",
            IsThinking = true,
            Timestamp = DateTime.Now
        };
        Messages.Add(_thinkingMessage);
        
        try
        {
            _waitingForResponse = true;
            StartThinkingAnimation();

            // Build conversation from existing messages (exclude placeholder)
            var convo = Messages
                .Where(m => m is not ToolCallChatMessage && m is not AssistantChatMessage { IsThinking: true })
                .Select(m => (role: m is UserChatMessage ? "user" : "assistant", content: m.Text))
                .ToList();

            var response = await _ai.Chat(convo);

            // remove Thinking... placeholder
            StopThinkingAnimation();
            if (_thinkingMessage != null) Messages.Remove(_thinkingMessage);
            _thinkingMessage = null;

            Messages.Add(new AssistantChatMessage { Text = response, Timestamp = DateTime.Now });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[LLM Error] {ex}");
            StopThinkingAnimation();
            if (_thinkingMessage != null) Messages.Remove(_thinkingMessage);
            _thinkingMessage = null;
            Messages.Add(new AssistantChatMessage { Text = "[LLM Error] " + ex.Message, Timestamp = DateTime.Now });
        }
        finally
        {
            _waitingForResponse = false;
        }
    }

    private void StartThinkingAnimation()
    {
        var progress = 0;
        _thinkingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _thinkingTimer.Tick += (_, _) =>
        {
            if (_thinkingMessage is null) return;
            _thinkingMessage.Text = "Thinking" + new string('.', progress);
            _thinkingMessage.OnTextUpdated();
            progress = (progress + 1) % 4;
        };
        _thinkingTimer.Start();
    }

    private void StopThinkingAnimation()
    {
        _thinkingTimer?.Stop();
        _thinkingTimer = null;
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

public abstract class ChatMessage : ObservableObject
{
    public string Text { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }

    public void OnTextUpdated() => OnPropertyChanged(nameof(Text));
}

public sealed class UserChatMessage : ChatMessage
{
}

public sealed class AssistantChatMessage : ChatMessage
{
    public bool IsThinking { get; set; }
}

public sealed class ToolCallChatMessage : ChatMessage
{
    public string ToolName
    {
        get => Text;
        set
        {
            Text = value;
            OnPropertyChanged(nameof(Text));
            OnPropertyChanged(nameof(ToolName));
        }
    }

    public string ActivityDetails { get; set; } = string.Empty;
    public string ActivityOutput { get; set; } = string.Empty;
    public bool HasActivityOutput => !string.IsNullOrWhiteSpace(ActivityOutput);
    public string ActivityId { get; init; } = string.Empty;

    public bool IsActivityExpanded
    {
        get;
        set => SetProperty(ref field, value);
    }

    public void OnActivityUpdated()
    {
        OnPropertyChanged(nameof(ActivityDetails));
        OnPropertyChanged(nameof(ActivityOutput));
        OnPropertyChanged(nameof(HasActivityOutput));
    }

}
