using CommunityToolkit.Mvvm.Input;

namespace GitTree.App.ViewModels;

public partial class ConfirmViewModel : ViewModelBase
{
    public ConfirmViewModel(string title, string message, string confirmLabel)
    {
        Title = title;
        Message = message;
        ConfirmLabel = confirmLabel;
    }

    public string Title { get; }
    public string Message { get; }
    public string ConfirmLabel { get; }
    public bool Confirmed { get; private set; }
    public event Action? CloseRequested;

    [RelayCommand]
    private void Confirm()
    {
        Confirmed = true;
        CloseRequested?.Invoke();
    }

    [RelayCommand]
    private void Cancel()
    {
        Confirmed = false;
        CloseRequested?.Invoke();
    }
}
