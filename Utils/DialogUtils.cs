using System.Threading.Tasks;
using MsBox.Avalonia;
using MsBox.Avalonia.Enums;

namespace Revbrrr.Utils;

public static class DialogUtils
{
    public static async Task ShowErrorAsync(string title, string message)
    {
        await MessageBoxManager
            .GetMessageBoxStandard(title, message, ButtonEnum.Ok, Icon.Error)
            .ShowAsync();
    }
}
