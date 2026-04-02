using Dock.Model.Mvvm.Controls;

namespace Revbrrr.ViewModels.Panels;

public class DisassemblyToolViewModel : Tool
{
    public DisassemblyToolViewModel()
    {
        Id = "Disassembly";
        Title = "Disassembly";
        CanFloat = true;
        CanDrag = true;
    }
}
