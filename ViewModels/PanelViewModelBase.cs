namespace Revbrrr.ViewModels;

public abstract class PanelViewModelBase : ViewModelBase
{
    public string Title { get; set; }
    private bool _isVisible = true;
    public bool IsVisible
    {
        get => _isVisible;
        set => SetProperty(ref _isVisible, value);
    }
}