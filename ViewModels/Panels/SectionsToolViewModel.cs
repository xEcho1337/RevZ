using Dock.Model.Mvvm.Controls;

namespace Revbrrr.ViewModels.Panels;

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
