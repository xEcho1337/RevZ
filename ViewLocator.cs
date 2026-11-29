using Avalonia.Controls;
using Avalonia.Controls.Templates;
using RevZ.ViewModels;
using RevZ.ViewModels.Panels.Chat;
using RevZ.ViewModels.Settings;
using RevZ.Views;
using RevZ.Views.Panels;

namespace RevZ;

public class ViewLocator : IDataTemplate
{
    public Control? Build(object? param)
    {
        return param switch
        {
            SettingsViewModel settings => new SettingsView(settings),
            WorkspacePaneViewModel pane => new WorkspacePaneView(pane),
            ChatToolViewModel chat => new AgentChatView { DataContext = chat },
            null => null,
            _ => new TextBlock { Text = "Not Found: " + param.GetType().FullName }
        };
    }

    public bool Match(object? data) => data is SettingsViewModel
        or WorkspacePaneViewModel
        or ChatToolViewModel;
}
