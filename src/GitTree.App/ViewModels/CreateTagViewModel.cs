using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitTree.Core;

namespace GitTree.App.ViewModels;

public partial class CreateTagViewModel : ViewModelBase
{
    private readonly HashSet<string> _existing;

    public CreateTagViewModel(CommitNode commit, IEnumerable<string> existingTags, IReadOnlyList<string> remotes)
    {
        CommitLabel = $"{commit.ShortSha}  {commit.Subject}";
        _existing = new HashSet<string>(existingTags, StringComparer.Ordinal);
        Remotes = remotes;
        HasRemotes = remotes.Count > 0;
        _selectedRemote = remotes.FirstOrDefault(r => r == "origin") ?? remotes.FirstOrDefault();
    }

    public string CommitLabel { get; }
    public IReadOnlyList<string> Remotes { get; }
    public bool HasRemotes { get; }
    public bool Confirmed { get; private set; }
    public string ConfirmedName { get; private set; } = "";
    public string? ConfirmedMessage { get; private set; }
    public event Action? CloseRequested;

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _pushToRemote;
    [ObservableProperty] private string? _selectedRemote;
    [ObservableProperty] private string _errorMessage = "";

    [RelayCommand]
    private void Confirm()
    {
        var name = Name.Trim();
        var error = BranchRefNames.ValidateTag(name);
        if (error is not null)
        {
            ErrorMessage = error;
            return;
        }

        if (_existing.Contains(name))
        {
            ErrorMessage = $"A tag named {name} already exists.";
            return;
        }

        if (PushToRemote && string.IsNullOrWhiteSpace(SelectedRemote))
        {
            ErrorMessage = "Pick a remote to push the tag to.";
            return;
        }

        ConfirmedName = name;
        ConfirmedMessage = string.IsNullOrWhiteSpace(Message) ? null : Message.Trim();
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
