using Dock.Model.Mvvm.Controls;

namespace Revbro.ViewModels.Panels;

public class SectionsToolViewModel : Tool
{
    public SectionsToolViewModel()
    {
        Id = "Sections";
        Title = "Sections";
        CanFloat = true;
        CanDrag = true;
    }
}
