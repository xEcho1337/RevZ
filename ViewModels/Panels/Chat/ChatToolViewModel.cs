using Dock.Model.Mvvm.Controls;
using Revbro.Core;
using Revbro.Core.Llm;

namespace Revbro.ViewModels.Panels.Chat;

public class ChatToolViewModel : Tool
{
    public ChatSessionViewModel ViewModel { get; }

    public ChatToolViewModel(LlmClient llmClient)
    {
        Id = "Chat";
        Title = "AI Chat";
        CanFloat = true;
        CanDrag = true;
        IsOpen = false;

        ViewModel = new ChatSessionViewModel(llmClient);
    }
}