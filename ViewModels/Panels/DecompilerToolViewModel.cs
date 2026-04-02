using Dock.Model.Mvvm.Controls;

namespace Revbrrr.ViewModels.Panels;

public class DecompilerToolViewModel : Tool
{
    public DecompilerToolViewModel()
    {
        Id = "Decompiler";
        Title = "Decompiler";
        CanFloat = true;
        CanDrag = true;
    }
}
