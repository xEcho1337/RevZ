using Dock.Model.Mvvm.Controls;

namespace Revbro.ViewModels.Panels;

public class FunctionsToolViewModel : Tool
{
    public FunctionsToolViewModel()
    {
        Id = "Functions";
        Title = "Functions";
        CanFloat = true;
        CanDrag = true;
    }
}
