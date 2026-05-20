using Dock.Model.Mvvm.Controls;

namespace Revbro.ViewModels.Panels;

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
