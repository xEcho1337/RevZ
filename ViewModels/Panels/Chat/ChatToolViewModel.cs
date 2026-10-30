using Dock.Model.Mvvm.Controls;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using System.Threading.Tasks;
using System.Text.Json;
using RevZ.Core.Agent;
using RevZ.Core.AI;
using RevZ.Core.AI.MCP;
using RevZ.Utils;

namespace RevZ.ViewModels.Panels.Chat;

public class ChatToolViewModel : Tool
{
    public ObservableCollection<ChatSessionViewModel> Sessions { get; } = [];
    private ChatSessionViewModel _currentSession;
    private IReadOnlyList<string> _availableModels = [];
    public ChatSessionViewModel ViewModel => _currentSession;
    public IRelayCommand NewChatCommand { get; }

    public bool NoMessagesShown => ViewModel.Messages.Count == 0;

    public ChatToolViewModel(AiClient aiClient)
    {
        Id = "Chat";
        Title = "AI Chat";
        CanFloat = true;
        CanDrag = true;
        IsOpen = false;

        _currentSession = new ChatSessionViewModel(aiClient) { IsCurrent = true };
        _currentSession.AddQuestionDemo();
        Sessions.Add(_currentSession);
        _availableModels = _currentSession.Models.ToArray();
        NewChatCommand = new RelayCommand(() => NewChat());
        aiClient.ToolApprovalRequested = ConfirmToolAsync;
    }

    public void SelectSession(ChatSessionViewModel session)
    {
        if (!Sessions.Contains(session) || ReferenceEquals(session, _currentSession)) return;
        _currentSession.IsCurrent = false;
        _currentSession = session;
        _currentSession.IsCurrent = true;
        OnPropertyChanged(nameof(ViewModel));
        OnPropertyChanged(nameof(NoMessagesShown));
    }

    public ChatSessionViewModel NewChat()
    {
        var session = new ChatSessionViewModel(ViewModel.Client.CreateChatClient());
        session.SetModels(_availableModels);
        Sessions.Add(session);
        SelectSession(session);
        return session;
    }

    public void SetModels(IEnumerable<string> models)
    {
        _availableModels = models.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var session in Sessions)
            session.SetModels(_availableModels);
    }

    public void CloseSession(ChatSessionViewModel session)
    {
        var index = Sessions.IndexOf(session);
        if (index < 0) return;

        var wasCurrent = ReferenceEquals(session, _currentSession);
        Sessions.RemoveAt(index);

        if (Sessions.Count == 0)
        {
            NewChat();
            return;
        }

        if (wasCurrent)
            SelectSession(Sessions[Math.Min(index, Sessions.Count - 1)]);
    }

    private static Task<bool> ConfirmToolAsync(AiToolCall call)
    {
        var arguments = JsonSerializer.Serialize(call.Arguments, new JsonSerializerOptions { WriteIndented = true });
        return DialogUtils.ShowConfirmationAsync("Confirm AI action",
            $"The assistant wants to execute '{call.Name}'.\n\n{arguments}");
    }
}
