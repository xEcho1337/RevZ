using System.Threading.Tasks;
using MsBox.Avalonia;
using MsBox.Avalonia.Enums;

namespace Disassembler.Services;

public static class DialogService
{
    public static async Task ShowErrorAsync(string title, string message)
    {
        await MessageBoxManager
            .GetMessageBoxStandard(title, message, ButtonEnum.Ok, Icon.Error)
            .ShowAsync();
    }
}
