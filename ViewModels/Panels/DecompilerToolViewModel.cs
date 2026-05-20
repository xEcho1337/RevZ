using Dock.Model.Mvvm.Controls;

namespace Revbro.ViewModels.Panels;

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
