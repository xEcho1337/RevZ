using MsBox.Avalonia;
using MsBox.Avalonia.Enums;

namespace Revbro.Utils;

public static class DialogUtils
{
    public static void ShowErrorAsync(string title, string message)
    {
        MessageBoxManager
            .GetMessageBoxStandard(title, message, ButtonEnum.Ok, Icon.Error)
            .ShowAsync();
    }
}
