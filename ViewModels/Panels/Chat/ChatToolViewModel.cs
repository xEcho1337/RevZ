using Dock.Model.Mvvm.Controls;
using System.Threading.Tasks;
using System.Text.Json;
using Revbro.Core.Agent;
using Revbro.Core.AI;
using Revbro.Core.AI.MCP;
using Revbro.Utils;

namespace Revbro.ViewModels.Panels.Chat;

public class ChatToolViewModel : Tool
{
    public ChatSessionViewModel ViewModel { get; }

    public bool NoMessagesShown => ViewModel.Messages.Count == 0;

    public ChatToolViewModel(AiClient aiClient)
    {
        Id = "Chat";
        Title = "AI Chat";
        CanFloat = true;
        CanDrag = true;
        IsOpen = false;

        ViewModel = new ChatSessionViewModel(aiClient);
        aiClient.ToolApprovalRequested = ConfirmToolAsync;
    }

    private static Task<bool> ConfirmToolAsync(AiToolCall call)
    {
        var arguments = JsonSerializer.Serialize(call.Arguments, new JsonSerializerOptions { WriteIndented = true });
        return DialogUtils.ShowConfirmationAsync("Confirm AI action",
            $"The assistant wants to execute '{call.Name}'.\n\n{arguments}");
    }
}
