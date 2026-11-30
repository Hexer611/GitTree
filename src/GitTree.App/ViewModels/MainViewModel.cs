using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitTree.Core;
using GitTree.Git.Cli;
using GitTree.Git.LibGit2;
using GitTree.App.Views;

namespace GitTree.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly SettingsStore _settings = new();
    private IGitRepository? _repo;
    private GitRepositoryWatcher? _watcher;
    private bool _suppressWatch;
    private int _watchGate;
    private int _refreshSerial;
    private bool _preserveError;
    private List<string> _unstagedSelection = [];
    private List<string> _stagedSelection = [];
    private List<DiffLine> _diffLineSelection = [];
    private IReadOnlyList<BranchRef> _branches = [];
    private IReadOnlyList<RemoteInfo> _remotes = [];
    private IReadOnlyList<TagRef> _tags = [];
    private const int HistoryPageSize = 400;
    private int _historyLimit = HistoryPageSize;
    private bool _keepCommitScroll;
    private string? _amendPrefill;

    public Window? Host { get; set; }

    [ObservableProperty] private string _windowTitle = "GitTree";
    [ObservableProperty] private string _repoPath = "No repository open";
    [ObservableProperty] private string _currentBranch = "";
    [ObservableProperty] private bool _isDetached;
    [ObservableProperty] private string _statusMessage = "Open a Git repository to get started.";
    [ObservableProperty] private string _errorMessage = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _hasRepo;
    [ObservableProperty] private bool _isMissingRepo;
    [ObservableProperty] private string _missingRepoName = "";
    [ObservableProperty] private string _missingRepoPath = "";
    [ObservableProperty] private bool _isMerging;
    [ObservableProperty] private bool _isRebasing;
    [ObservableProperty] private string _commitMessage = "";
    [ObservableProperty] private bool _amendCommit;
    [ObservableProperty] private bool _hasMoreCommits;
    [ObservableProperty] private bool _isLoadingMoreCommits;
    [ObservableProperty] private string _newBranchName = "";
    [ObservableProperty] private string _conflictFileText = "";
    [ObservableProperty] private string _diffHeader = "Diff";
    [ObservableProperty] private int _removedLineCount;
    [ObservableProperty] private int _addedLineCount;
    [ObservableProperty] private int _selectedDiffChangeCount;
    [ObservableProperty] private DiffKind? _activeDiffKind;
    [ObservableProperty] private bool _showConflictEditor;
    [ObservableProperty] private int _unstagedCount;
    [ObservableProperty] private int _stagedCount;
    [ObservableProperty] private int _conflictCount;
    [ObservableProperty] private bool _hasConflicts;
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private bool _hasRecents;
    [ObservableProperty] private int _localCount;
    [ObservableProperty] private int _remoteCount;
    [ObservableProperty] private int _tagCount;
    [ObservableProperty] private int _stashCount;
    [ObservableProperty] private int _worktreeCount;
    [ObservableProperty] private bool _isShowingCommitFiles;
    [ObservableProperty] private string _revisionFilesHeading = "CHANGED IN COMMIT";
    [ObservableProperty] private string _revisionFilesSha = "";
    [ObservableProperty] private string _revisionFilesSubject = "";
    [ObservableProperty] private bool _needsRefresh;
    [ObservableProperty] private int _aheadCount;
    [ObservableProperty] private int _behindCount;
    [ObservableProperty] private bool _hasUpstream;
    [ObservableProperty] private bool _hasAhead;
    [ObservableProperty] private bool _hasBehind;
    [ObservableProperty] private bool _isInSync;
    [ObservableProperty] private bool _hasNoUpstream;
    [ObservableProperty] private string _upstreamName = "";
    [ObservableProperty] private bool _hasConfiguredPushTarget;
    [ObservableProperty] private string _configuredPushTarget = "";
    [ObservableProperty] private string _aheadBadge = "";
    [ObservableProperty] private string _behindBadge = "";
    [ObservableProperty] private bool _localSectionExpanded = true;
    [ObservableProperty] private bool _remotesSectionExpanded = true;
    [ObservableProperty] private bool _tagsSectionExpanded;
    [ObservableProperty] private bool _stashesSectionExpanded;
    [ObservableProperty] private bool _worktreesSectionExpanded = true;

    private string? _pendingStatus;
    private bool _suppressRecentSelect;

    public ObservableCollection<RecentRepoItem> RecentRepositories { get; } = [];
    public ObservableCollection<CommitNode> Commits { get; } = [];
    public ObservableCollection<FileChange> Unstaged { get; } = [];
    public ObservableCollection<FileChange> Staged { get; } = [];
    public ObservableCollection<FileChange> Conflicts { get; } = [];
    public ObservableCollection<FileChange> CommitFiles { get; } = [];
    public ObservableCollection<RefTreeNode> LocalTree { get; } = [];
    public ObservableCollection<RefTreeNode> RemoteTree { get; } = [];
    public ObservableCollection<RefTreeNode> TagTree { get; } = [];
    public ObservableCollection<RefTreeNode> StashTree { get; } = [];
    public ObservableCollection<RefTreeNode> WorktreeTree { get; } = [];
    public ObservableCollection<DiffLine> DiffLines { get; } = [];

    [ObservableProperty] private CommitNode? _selectedCommit;
    [ObservableProperty] private FileChange? _selectedUnstaged;
    [ObservableProperty] private FileChange? _selectedStaged;
    [ObservableProperty] private FileChange? _selectedConflict;
    [ObservableProperty] private FileChange? _selectedCommitFile;
    [ObservableProperty] private RefTreeNode? _selectedLocalNode;
    [ObservableProperty] private RefTreeNode? _selectedRemoteNode;
    [ObservableProperty] private RefTreeNode? _selectedTagNode;
    [ObservableProperty] private RefTreeNode? _selectedStashNode;
    [ObservableProperty] private RefTreeNode? _selectedWorktreeNode;
    [ObservableProperty] private BranchRef? _selectedLocalBranch;
    [ObservableProperty] private BranchRef? _selectedRemoteBranch;
    [ObservableProperty] private TagRef? _selectedTag;
    [ObservableProperty] private StashEntry? _selectedStash;
    [ObservableProperty] private WorktreeInfo? _selectedWorktree;
    [ObservableProperty] private RecentRepoItem? _selectedRecent;

    public string CommitButtonLabel => AmendCommit ? "Amend last commit" : "Commit";
    public bool ShowWorkspace => HasRepo && !IsMissingRepo;
    public bool ShowHome => !HasRepo && !IsMissingRepo;
    public bool HasSelectedLocalBranch => SelectedLocalBranch is not null;

    public bool HasConflictOperation => IsMerging || IsRebasing || ConflictCount > 0;
    public bool HasDiffLineStats => RemovedLineCount > 0 || AddedLineCount > 0;
    public bool HasRemovedLineStats => RemovedLineCount > 0;
    public bool HasAddedLineStats => AddedLineCount > 0;
    public bool HasSelectedDiffLines => SelectedDiffChangeCount > 0;
    public bool CanStageSelectedDiffLines => HasSelectedDiffLines && ActiveDiffKind == DiffKind.WorkTree && !IsShowingCommitFiles && !ShowConflictEditor;
    public bool CanDiscardSelectedDiffLines => CanStageSelectedDiffLines;
    public bool CanUnstageSelectedDiffLines => HasSelectedDiffLines && ActiveDiffKind == DiffKind.Index && !IsShowingCommitFiles && !ShowConflictEditor;
    public string SelectedDiffChangeCountText => SelectedDiffChangeCount == 1 ? "1 line" : $"{SelectedDiffChangeCount} lines";

    public MainViewModel()
    {
        var layout = _settings.Load();
        _localSectionExpanded = layout.SidebarLocalExpanded;
        _remotesSectionExpanded = layout.SidebarRemotesExpanded;
        _tagsSectionExpanded = layout.SidebarTagsExpanded;
        _stashesSectionExpanded = layout.SidebarStashesExpanded;
        _worktreesSectionExpanded = layout.SidebarWorktreesExpanded;

        var projects = _settings.LoadRecentProjects();
        foreach (var path in projects)
        {
            RecentRepositories.Add(new RecentRepoItem
            {
                Path = path,
                Name = GitRepositoryLocator.FolderName(path)
            });
        }

        HasRecents = RecentRepositories.Count > 0;
        _ = LoadRecentDetailsAsync();
    }

    partial void OnAmendCommitChanged(bool value)
    {
        OnPropertyChanged(nameof(CommitButtonLabel));
        if (value)
        {
            _ = PrefillAmendMessageAsync();
            return;
        }

        // Leaving amend mode: drop the message we filled in, keep anything the user typed.
        if (_amendPrefill is not null && CommitMessage == _amendPrefill)
            CommitMessage = "";
        _amendPrefill = null;
    }

    private async Task PrefillAmendMessageAsync()
    {
        if (_repo is null || !string.IsNullOrWhiteSpace(CommitMessage))
            return;

        try
        {
            var message = await _repo.GetCommitMessageAsync("HEAD");
            if (!AmendCommit || !string.IsNullOrWhiteSpace(CommitMessage))
                return;
            _amendPrefill = message;
            CommitMessage = message;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Cannot amend: {ex.Message}";
            AmendCommit = false;
        }
    }

    partial void OnErrorMessageChanged(string value) => HasError = !string.IsNullOrWhiteSpace(value);

    partial void OnHasRepoChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowWorkspace));
        OnPropertyChanged(nameof(ShowHome));
    }

    partial void OnIsMissingRepoChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowWorkspace));
        OnPropertyChanged(nameof(ShowHome));
    }

    partial void OnLocalSectionExpandedChanged(bool value) => PersistSidebarLayout();
    partial void OnRemotesSectionExpandedChanged(bool value) => PersistSidebarLayout();
    partial void OnTagsSectionExpandedChanged(bool value) => PersistSidebarLayout();
    partial void OnStashesSectionExpandedChanged(bool value) => PersistSidebarLayout();
    partial void OnWorktreesSectionExpandedChanged(bool value) => PersistSidebarLayout();

    private void PersistSidebarLayout()
    {
        _settings.Update(s =>
        {
            s.SidebarLocalExpanded = LocalSectionExpanded;
            s.SidebarRemotesExpanded = RemotesSectionExpanded;
            s.SidebarTagsExpanded = TagsSectionExpanded;
            s.SidebarStashesExpanded = StashesSectionExpanded;
            s.SidebarWorktreesExpanded = WorktreesSectionExpanded;
        });
    }

    partial void OnSelectedUnstagedChanged(FileChange? value)
    {
        if (value is null || IsShowingCommitFiles)
            return;
        if (value.IsConflict)
            _ = LoadConflictFileAsync(value);
        else
            _ = LoadWorktreeDiffAsync(value, DiffKind.WorkTree);
    }

    partial void OnSelectedStagedChanged(FileChange? value)
    {
        if (value is not null && !IsShowingCommitFiles)
            _ = LoadWorktreeDiffAsync(value, DiffKind.Index);
    }

    partial void OnSelectedConflictChanged(FileChange? value)
    {
        if (value is not null)
            _ = LoadConflictFileAsync(value);
    }

    partial void OnSelectedCommitChanged(CommitNode? value)
    {
        if (value is not null)
        {
            if (SelectedStashNode is not null)
                SelectedStashNode = null;
            IsShowingCommitFiles = true;
            ApplyBranchHighlight(SoleBranchTip(value) ?? SelectedLocalBranch?.TipSha ?? SelectedRemoteBranch?.TipSha);
            _ = LoadCommitAsync(value);
            return;
        }

        ApplyBranchHighlight(SelectedLocalBranch?.TipSha ?? SelectedRemoteBranch?.TipSha);
        if (SelectedStash is null)
        {
            IsShowingCommitFiles = false;
            _ = ShowWorkingTreeDiffAsync();
        }
    }

    [RelayCommand]
    private void ShowWorkingTree()
    {
        SelectedCommit = null;
        SelectedStashNode = null;
        SelectedCommitFile = null;
    }

    partial void OnSelectedCommitFileChanged(FileChange? value)
    {
        if (value is null)
            return;
        if (SelectedStash is not null)
            _ = LoadStashFileDiffAsync(SelectedStash, value);
        else if (SelectedCommit is not null)
            _ = LoadCommitFileDiffAsync(SelectedCommit, value);
    }

    partial void OnSelectedRecentChanged(RecentRepoItem? value)
    {
        if (_suppressRecentSelect || value is null)
            return;
        if (HasRepo && GitRepositoryLocator.IsSameProject(RepoPath, value.Path))
            return;

        // ComboBox selection must finish before we touch the recents list.
        var path = value.Path;
        Dispatcher.UIThread.Post(() => _ = OpenRepositoryAsync(path, bumpRecent: false));
    }

    partial void OnSelectedLocalNodeChanged(RefTreeNode? value)
    {
        SelectedLocalBranch = value?.Branch;
        ApplyBranchHighlight(value?.Branch?.TipSha ?? SelectedRemoteBranch?.TipSha);
        RevealCommit(value?.Branch?.TipSha);
    }

    partial void OnSelectedLocalBranchChanged(BranchRef? value) =>
        OnPropertyChanged(nameof(HasSelectedLocalBranch));

    partial void OnSelectedRemoteNodeChanged(RefTreeNode? value)
    {
        SelectedRemoteBranch = value?.Branch;
        ApplyBranchHighlight(value?.Branch?.TipSha ?? SelectedLocalBranch?.TipSha);
        RevealCommit(value?.Branch?.TipSha);
    }

    partial void OnSelectedTagNodeChanged(RefTreeNode? value)
    {
        SelectedTag = value?.Tag;
        RevealCommit(value?.Tag?.TargetSha);
    }

    partial void OnSelectedStashNodeChanged(RefTreeNode? value)
    {
        SelectedStash = value?.Stash;
        if (SelectedStash is not null)
        {
            if (SelectedCommit is not null)
                SelectedCommit = null;
            IsShowingCommitFiles = true;
            _ = LoadStashAsync(SelectedStash);
            return;
        }

        if (SelectedCommit is null)
        {
            IsShowingCommitFiles = false;
            _ = ShowWorkingTreeDiffAsync();
        }
    }

    partial void OnSelectedWorktreeNodeChanged(RefTreeNode? value)
    {
        SelectedWorktree = value?.Worktree;
        RevealCommit(value?.Worktree?.HeadSha);
    }

    public event Action<CommitNode>? CommitRevealed;

    private void RevealCommit(string? sha)
    {
        if (string.IsNullOrWhiteSpace(sha) || Commits.Count == 0)
            return;

        var commit = Commits.FirstOrDefault(c =>
            c.Sha.StartsWith(sha, StringComparison.OrdinalIgnoreCase)
            || sha.StartsWith(c.Sha, StringComparison.OrdinalIgnoreCase));
        if (commit is null)
        {
            StatusMessage = "That commit is not in the loaded graph.";
            return;
        }

        SelectedCommit = commit;
        CommitRevealed?.Invoke(commit);
    }

    private string? SoleBranchTip(CommitNode commit)
    {
        var tips = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var branch in _branches)
        {
            var name = branch.IsRemote ? RemoteCheckout.LocalNameFromRemote(branch.Name) : branch.Name;
            if (string.IsNullOrWhiteSpace(name) || name.Equals("HEAD", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!tips.ContainsKey(name) || !branch.IsRemote)
                tips[name] = branch.TipSha;
        }

        string? found = null;
        foreach (var pair in tips)
        {
            var owned = BranchCommitLine.OwnCommits(pair.Value, tips.Values, Commits);
            if (!owned.Contains(commit.Sha))
                continue;
            if (found is not null)
                return null;
            found = pair.Value;
        }

        return found;
    }

    private void ApplyBranchHighlight(string? tipSha)
    {
        var dots = new bool[Commits.Count];
        var lanes = new List<int>[Commits.Count];
        var active = false;
        if (!string.IsNullOrWhiteSpace(tipSha) && Commits.Count > 0)
        {
            var owned = BranchCommitLine.OwnCommits(
                tipSha,
                _branches.Select(branch => branch.TipSha),
                Commits);
            if (owned.Count > 0)
            {
                active = true;
                var rowOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < Commits.Count; i++)
                    rowOf.TryAdd(Commits[i].Sha, i);

                for (var i = 0; i < Commits.Count; i++)
                {
                    var commit = Commits[i];
                    if (!owned.Contains(commit.Sha))
                        continue;

                    dots[i] = true;
                    var end = i;
                    var parent = commit.ParentShas.FirstOrDefault(sha => !string.IsNullOrWhiteSpace(sha));
                    if (parent is not null && rowOf.TryGetValue(parent, out var parentRow))
                        end = parentRow;

                    for (var row = i; row <= end && row < Commits.Count; row++)
                    {
                        lanes[row] ??= [];
                        if (!lanes[row].Contains(commit.Lane))
                            lanes[row].Add(commit.Lane);
                    }
                }
            }
        }

        for (var i = 0; i < Commits.Count; i++)
            Commits[i].SetGraphHighlight(active, dots[i], lanes[i] ?? []);
    }

    partial void OnIsMergingChanged(bool value) => OnPropertyChanged(nameof(HasConflictOperation));
    partial void OnIsRebasingChanged(bool value) => OnPropertyChanged(nameof(HasConflictOperation));
    partial void OnConflictCountChanged(int value) => OnPropertyChanged(nameof(HasConflictOperation));
    partial void OnRemovedLineCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasDiffLineStats));
        OnPropertyChanged(nameof(HasRemovedLineStats));
        OnPropertyChanged(nameof(RemovedLineCountText));
    }

    partial void OnAddedLineCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasDiffLineStats));
        OnPropertyChanged(nameof(HasAddedLineStats));
        OnPropertyChanged(nameof(AddedLineCountText));
    }

    partial void OnSelectedDiffChangeCountChanged(int value) => NotifyDiffLineCommands();
    partial void OnActiveDiffKindChanged(DiffKind? value) => NotifyDiffLineCommands();
    partial void OnIsShowingCommitFilesChanged(bool value) => NotifyDiffLineCommands();
    partial void OnShowConflictEditorChanged(bool value) => NotifyDiffLineCommands();

    private void NotifyDiffLineCommands()
    {
        OnPropertyChanged(nameof(HasSelectedDiffLines));
        OnPropertyChanged(nameof(CanStageSelectedDiffLines));
        OnPropertyChanged(nameof(CanDiscardSelectedDiffLines));
        OnPropertyChanged(nameof(CanUnstageSelectedDiffLines));
        OnPropertyChanged(nameof(SelectedDiffChangeCountText));
        StageSelectedLinesCommand.NotifyCanExecuteChanged();
        DiscardSelectedLinesCommand.NotifyCanExecuteChanged();
        UnstageSelectedLinesCommand.NotifyCanExecuteChanged();
    }

    public string RemovedLineCountText => $"−{RemovedLineCount}";
    public string AddedLineCountText => $"+{AddedLineCount}";

    [RelayCommand]
    private async Task OpenRepositoryAsync()
    {
        if (Host is null)
            return;

        var folders = await Host.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Git repository",
            AllowMultiple = false
        });
        var folder = folders.FirstOrDefault();
        if (folder is null)
            return;

        var path = folder.Path.LocalPath;
        await OpenRepositoryAsync(path);
    }

    [RelayCommand]
    private Task OpenRecentAsync(RecentRepoItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Path))
            return Task.CompletedTask;
        return OpenRepositoryAsync(item.Path);
    }

    [RelayCommand]
    private void RemoveRecent(RecentRepoItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Path))
            return;

        var path = item.Path;
        _settings.ForgetRepository(path);

        _suppressRecentSelect = true;
        try
        {
            for (var i = RecentRepositories.Count - 1; i >= 0; i--)
            {
                var recent = RecentRepositories[i];
                if (GitRepositoryLocator.PathsEqual(recent.Path, path)
                    || GitRepositoryLocator.IsSameProject(recent.Path, path))
                    RecentRepositories.RemoveAt(i);
            }

            HasRecents = RecentRepositories.Count > 0;
            if (SelectedRecent is not null
                && (GitRepositoryLocator.PathsEqual(SelectedRecent.Path, path)
                    || GitRepositoryLocator.IsSameProject(SelectedRecent.Path, path)))
                SelectedRecent = RecentRepositories.FirstOrDefault();
        }
        finally
        {
            _suppressRecentSelect = false;
        }

        if (HasRepo && GitRepositoryLocator.IsSameProject(RepoPath, path))
            CloseWorkspace();
        if (IsMissingRepo && GitRepositoryLocator.PathsEqual(MissingRepoPath, path))
            ReturnToHome();

        StatusMessage = $"Removed {item.Name} from GitTree. The folder was not deleted.";
    }

    [RelayCommand]
    private void RemoveCurrentRepository()
    {
        if (!HasRepo)
            return;

        var current = RecentRepositories.FirstOrDefault(r =>
            GitRepositoryLocator.PathsEqual(r.Path, RepoPath)
            || GitRepositoryLocator.IsSameProject(r.Path, RepoPath));
        RemoveRecent(current ?? new RecentRepoItem
        {
            Path = RepoPath,
            Name = GitRepositoryLocator.FolderName(RepoPath)
        });
    }

    private void CloseWorkspace()
    {
        _watcher?.Dispose();
        _watcher = null;
        _repo?.Dispose();
        _repo = null;
        HasRepo = false;
        RepoPath = "No repository open";
        WindowTitle = "GitTree";
        CurrentBranch = "";
        NeedsRefresh = false;
        ErrorMessage = "";
    }

    [RelayCommand]
    private void ReturnToHome()
    {
        IsMissingRepo = false;
        MissingRepoName = "";
        MissingRepoPath = "";
        _suppressRecentSelect = true;
        try
        {
            SelectedRecent = null;
        }
        finally
        {
            _suppressRecentSelect = false;
        }

        StatusMessage = "Open a Git repository to get started.";
        ErrorMessage = "";
        WindowTitle = "GitTree";
        RepoPath = "No repository open";
    }

    private void ShowMissingRepository(string path)
    {
        CloseWorkspace();
        IsMissingRepo = true;
        MissingRepoPath = path;
        MissingRepoName = GitRepositoryLocator.FolderName(path);
        WindowTitle = $"GitTree — {MissingRepoName}";
        RepoPath = path;
        StatusMessage = "That repository folder is gone.";
        ErrorMessage = "This Git repository was deleted or moved.";
    }

    [RelayCommand]
    private async Task CloneRepositoryAsync()
    {
        if (Host is null)
            return;

        var settings = _settings.Load();
        var lastParent = settings.LastCloneParent;
        if (string.IsNullOrWhiteSpace(lastParent) && RecentRepositories.Count > 0)
            lastParent = GitClonePaths.ParentOf(RecentRepositories[0].Path);

        var vm = new CloneRepositoryViewModel(lastParent)
        {
            Host = Host
        };
        var window = new CloneRepositoryWindow
        {
            DataContext = vm
        };
        await window.ShowDialog(Host);
        if (!vm.Confirmed)
            return;

        try
        {
            IsBusy = true;
            ErrorMessage = "";
            StatusMessage = "Cloning repository…";
            await GitCloner.CloneAsync(vm.Url.Trim(), vm.Destination.Trim());
            _settings.Update(s => s.LastCloneParent = GitClonePaths.ParentOf(vm.Destination));
            await OpenRepositoryAsync(vm.Destination.Trim());
            StatusMessage = "Cloned and opened the repository.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Clone failed.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task OpenSettingsAsync()
    {
        if (Host is null)
            return;

        var window = new SettingsWindow
        {
            DataContext = new SettingsViewModel()
        };
        await window.ShowDialog(Host);
    }

    [RelayCommand]
    private void OpenTerminal()
    {
        if (_repo is null)
            return;

        var folder = _repo.WorkingDirectory;
        var gitBash = GitBash.FindInstalled();
        if (gitBash is null)
        {
            ErrorMessage = "Git Bash was not found. Install Git for Windows to open a terminal in this folder.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = gitBash,
                WorkingDirectory = folder,
                UseShellExecute = false,
                ArgumentList = { GitBash.CdArgument(folder) }
            })?.Dispose();
            ErrorMessage = "";
            StatusMessage = "Opened Git Bash in this folder.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public Task OpenRepositoryAsync(string path) => OpenRepositoryAsync(path, bumpRecent: true);

    public async Task OpenRepositoryAsync(string path, bool bumpRecent)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path) || GitRepositoryLocator.FindRoot(path) is null)
        {
            ShowMissingRepository(path);
            return;
        }

        var root = GitRepositoryLocator.FindRoot(path)!;
        IsMissingRepo = false;
        MissingRepoName = "";
        MissingRepoPath = "";

        _watcher?.Dispose();
        _repo?.Dispose();
        _historyLimit = HistoryPageSize;
        AmendCommit = false;
        _repo = new GitCliRepository(root, new LibGit2HistoryReader()) { HistoryLimit = _historyLimit };
        _settings.RememberRepository(root);
        RememberRecent(root, bumpRecent);
        HasRecents = RecentRepositories.Count > 0;
        HasRepo = true;
        RepoPath = root;
        WindowTitle = $"GitTree — {GitRepositoryLocator.FolderName(root)}";
        _watcher = new GitRepositoryWatcher(root);
        _watcher.Changed += (_, _) =>
        {
            if (_suppressWatch)
                return;
            Dispatcher.UIThread.Post(() => NeedsRefresh = true);
        };
        await RefreshAsync();
        _ = LoadRecentDetailsAsync();
    }

    private void RememberRecent(string openedRoot, bool bump)
    {
        var projectRoot = GitRepositoryLocator.ResolveProjectForRecents(
            openedRoot, RecentRepositories.Select(r => r.Path));

        _suppressRecentSelect = true;
        try
        {
            DropWorktreesFromRecents();

            if (projectRoot is null)
            {
                var current = RecentRepositories.FirstOrDefault(r =>
                    GitRepositoryLocator.IsSameProject(r.Path, openedRoot));
                if (current is not null)
                    SyncSelectedRecent(current);
                return;
            }

            var existing = RecentRepositories.FirstOrDefault(r =>
                GitRepositoryLocator.PathsEqual(r.Path, projectRoot)
                || GitRepositoryLocator.IsSameProject(r.Path, projectRoot));

            if (existing is null)
            {
                existing = new RecentRepoItem
                {
                    Path = projectRoot,
                    Name = GitRepositoryLocator.FolderName(projectRoot)
                };
                RecentRepositories.Insert(0, existing);
            }
            else
            {
                existing.Path = projectRoot;
                existing.Name = GitRepositoryLocator.FolderName(projectRoot);
                var index = RecentRepositories.IndexOf(existing);
                if (bump && index > 0)
                    RecentRepositories.Move(index, 0);
            }

            while (RecentRepositories.Count > 12)
                RecentRepositories.RemoveAt(RecentRepositories.Count - 1);

            SyncSelectedRecent(existing);
        }
        finally
        {
            var selected = SelectedRecent;
            Dispatcher.UIThread.Post(() =>
            {
                _suppressRecentSelect = true;
                try
                {
                    if (selected is not null)
                        SyncSelectedRecent(selected);
                }
                finally
                {
                    _suppressRecentSelect = false;
                }
            });
        }
    }

    private void DropWorktreesFromRecents()
    {
        for (var i = RecentRepositories.Count - 1; i >= 0; i--)
        {
            if (GitRepositoryLocator.IsAuxiliaryWorktreePath(RecentRepositories[i].Path))
                RecentRepositories.RemoveAt(i);
        }
    }

    private void SyncSelectedRecent(RecentRepoItem item)
    {
        // ComboBox tracks SelectedIndex. Re-assign so it re-resolves after the list moves.
        SelectedRecent = null;
        SelectedRecent = item;
    }

    private async Task LoadRecentDetailsAsync()
    {
        var items = RecentRepositories.ToList();
        await Task.WhenAll(items.Select(FillRecentDetailsAsync));
    }

    private static async Task FillRecentDetailsAsync(RecentRepoItem item)
    {
        if (!Directory.Exists(item.Path))
        {
            item.Exists = false;
            item.Branch = "—";
            item.LastCommit = "Folder not found";
            item.LastCommitWhen = "";
            item.StatusLabel = "Missing";
            item.IsDirty = false;
            return;
        }

        try
        {
            var git = new GitCliRunner(item.Path);
            var branchTask = git.RunAsync(["rev-parse", "--abbrev-ref", "HEAD"], throwOnError: false);
            var logTask = git.RunAsync(["log", "-1", "--format=%s%n%ci"], throwOnError: false);
            var statusTask = git.RunAsync(["status", "--porcelain=v1"], throwOnError: false);
            await Task.WhenAll(branchTask, logTask, statusTask);

            item.Exists = true;
            var headState = HeadRefParser.Resolve(
                HeadRefParser.TryRead(GitDir.Resolve(item.Path)), branchTask.Result, null, null);
            item.Branch = headState.IsDetached ? "detached" : headState.CurrentBranch;

            var log = logTask.Result.Replace("\r\n", "\n").Trim();
            var logLines = log.Split('\n', 2);
            item.LastCommit = logLines.Length > 0 ? logLines[0].Trim() : "No commits yet";
            item.LastCommitWhen = logLines.Length > 1 ? FormatRelative(logLines[1].Trim()) : "";

            var dirty = statusTask.Result
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Length;
            item.IsDirty = dirty > 0;
            item.StatusLabel = dirty == 0 ? "Clean" : dirty == 1 ? "1 change" : $"{dirty} changes";
        }
        catch
        {
            item.Branch = "—";
            item.LastCommit = "Could not read Git status";
            item.LastCommitWhen = "";
            item.StatusLabel = "Unavailable";
            item.IsDirty = false;
        }
    }

    private static string FormatRelative(string isoDate)
    {
        if (!DateTimeOffset.TryParse(isoDate, out var when))
            return isoDate;

        var delta = DateTimeOffset.Now - when;
        if (delta.TotalMinutes < 1)
            return "just now";
        if (delta.TotalHours < 1)
            return $"{(int)delta.TotalMinutes}m ago";
        if (delta.TotalDays < 1)
            return $"{(int)delta.TotalHours}h ago";
        if (delta.TotalDays < 14)
            return $"{(int)delta.TotalDays}d ago";
        return when.ToLocalTime().ToString("MMM dd, yyyy");
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (_repo is null)
            return;

        var serial = ++_refreshSerial;
        try
        {
            IsBusy = true;
            if (!_preserveError)
                ErrorMessage = "";
            _preserveError = false;
            var snapshot = await _repo.RefreshAsync();
            if (serial != _refreshSerial)
                return;

            ApplySnapshot(snapshot);
            NeedsRefresh = false;
            StatusMessage = ConsumePendingStatus() ?? DefaultStatus(snapshot);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            if (serial == _refreshSerial)
                IsBusy = false;
        }
    }

    private void ApplySnapshot(RepositorySnapshot snapshot)
    {
        CurrentBranch = snapshot.CurrentBranch;
        IsDetached = snapshot.IsDetached;
        IsMerging = snapshot.Operation.IsMerging;
        IsRebasing = snapshot.Operation.IsRebasing;

        var selectedSha = SelectedCommit?.Sha;
        if (_keepCommitScroll)
            SyncInPlace(Commits, snapshot.Commits);
        else
            Replace(Commits, snapshot.Commits);
        if (_keepCommitScroll && selectedSha is not null && SelectedCommit is null)
            SelectedCommit = Commits.FirstOrDefault(c => c.Sha == selectedSha);
        HasMoreCommits = snapshot.Commits.Count >= _historyLimit;
        _tags = snapshot.Tags;
        Replace(Unstaged,
            snapshot.Changes.Where(c => c.IsConflict)
                .Concat(snapshot.Changes.Where(c => c.IsUnstaged && !c.IsConflict)));
        Replace(Staged, snapshot.Changes.Where(c => c.IsStaged));
        Replace(Conflicts, snapshot.Changes.Where(c => c.IsConflict));
        var local = snapshot.Branches.Where(b => !b.IsRemote).ToList();
        var remote = snapshot.Branches.Where(b => b.IsRemote).ToList();
        _branches = snapshot.Branches;
        _remotes = snapshot.Remotes;
        ReplaceTree(LocalTree, RefTreeNode.FromBranches(local));
        ReplaceTree(RemoteTree, RefTreeNode.FromBranches(remote));
        ReplaceTree(TagTree, RefTreeNode.FromTags(snapshot.Tags));
        ReplaceTree(StashTree, RefTreeNode.FromStashes(snapshot.Stashes));
        ReplaceTree(WorktreeTree, RefTreeNode.FromWorktrees(snapshot.Worktrees));
        LocalCount = local.Count;
        RemoteCount = remote.Count;
        TagCount = snapshot.Tags.Count;
        StashCount = snapshot.Stashes.Count;
        WorktreeCount = snapshot.Worktrees.Count;
        UnstagedCount = Unstaged.Count;
        StagedCount = Staged.Count;
        ConflictCount = Conflicts.Count;
        HasConflicts = ConflictCount > 0;

        AheadCount = snapshot.Sync.Ahead;
        BehindCount = snapshot.Sync.Behind;
        HasUpstream = snapshot.Sync.HasUpstream;
        ApplyBranchHighlight(SelectedLocalBranch?.TipSha ?? SelectedRemoteBranch?.TipSha);
        HasAhead = snapshot.Sync.HasAhead;
        HasBehind = snapshot.Sync.HasBehind;
        IsInSync = snapshot.Sync.IsInSync;
        var currentLocal = snapshot.Branches.FirstOrDefault(b => b.IsCurrent && !b.IsRemote);
        var configuredTarget = !snapshot.Sync.HasUpstream && !string.IsNullOrWhiteSpace(currentLocal?.Upstream)
            ? currentLocal!.Upstream!
            : "";
        HasConfiguredPushTarget = configuredTarget.Length > 0;
        ConfiguredPushTarget = configuredTarget.Length > 0 ? $"→ {configuredTarget}" : "";
        HasNoUpstream = !snapshot.IsDetached && !snapshot.Sync.HasUpstream && configuredTarget.Length == 0;
        UpstreamName = snapshot.Sync.Upstream ?? "";
        AheadBadge = $"↑ {snapshot.Sync.Ahead}";
        BehindBadge = $"↓ {snapshot.Sync.Behind}";
    }

    [RelayCommand]
    private Task StageAsync() => MutateAsync(r => r.StageAsync(SelectedFilePaths(_unstagedSelection, SelectedUnstaged)));

    [RelayCommand]
    private Task UnstageAsync() => MutateAsync(r => r.UnstageAsync(SelectedFilePaths(_stagedSelection, SelectedStaged)));

    [RelayCommand]
    private Task DiscardAsync() => MutateAsync(r => r.DiscardAsync(SelectedFilePaths(_unstagedSelection, SelectedUnstaged)));

    [RelayCommand(CanExecute = nameof(CanStageSelectedDiffLines))]
    private Task StageSelectedLinesAsync() => ApplySelectedDiffLinesAsync(DiffPatchAction.Stage);

    [RelayCommand(CanExecute = nameof(CanUnstageSelectedDiffLines))]
    private Task UnstageSelectedLinesAsync() => ApplySelectedDiffLinesAsync(DiffPatchAction.Unstage);

    [RelayCommand(CanExecute = nameof(CanDiscardSelectedDiffLines))]
    private Task DiscardSelectedLinesAsync() => ApplySelectedDiffLinesAsync(DiffPatchAction.Discard);

    private async Task ApplySelectedDiffLinesAsync(DiffPatchAction action)
    {
        var file = action == DiffPatchAction.Unstage ? SelectedStaged : SelectedUnstaged;
        if (file is null || _diffLineSelection.Count == 0)
            return;

        var selected = _diffLineSelection.ToList();
        var diff = DiffLines.ToList();
        var path = file.Path;
        var isUntracked = file.IndexStatus == FileChangeKind.Untracked;
        var allChanges = diff.Where(l => l.IsChange).ToList();
        var allSelected = allChanges.Count > 0 && allChanges.All(c => _diffLineSelection.Exists(s => ReferenceEquals(s, c)));

        await MutateAsync(async r =>
        {
            if (allSelected)
            {
                if (action == DiffPatchAction.Stage)
                    await r.StageAsync([path]);
                else if (action == DiffPatchAction.Unstage)
                    await r.UnstageAsync([path]);
                else
                    await r.DiscardAsync([path]);
                return;
            }

            if (action == DiffPatchAction.Discard && isUntracked)
            {
                var remaining = SelectedDiffPatch.KeepUnselectedNewFileContent(diff, selected);
                if (string.IsNullOrEmpty(remaining))
                    await r.DiscardAsync([path]);
                else
                    await r.WriteWorkingFileAsync(path, remaining);
                return;
            }

            var mode = action == DiffPatchAction.Stage
                ? SelectedDiffPatchMode.MatchOld
                : SelectedDiffPatchMode.MatchNew;
            var patch = SelectedDiffPatch.Build(
                diff,
                selected,
                path,
                mode,
                isNewFile: isUntracked,
                isDeletedFile: file.WorkTreeStatus == FileChangeKind.Deleted || file.IndexStatus == FileChangeKind.Deleted);
            if (string.IsNullOrWhiteSpace(patch))
                throw new InvalidOperationException("Those lines cannot be applied as a patch.");
            await r.ApplyDiffPatchAsync(patch, action);
        });

        RestoreFileAfterLineEdit(action, path);
    }

    private void RestoreFileAfterLineEdit(DiffPatchAction action, string path)
    {
        if (action == DiffPatchAction.Unstage)
        {
            SelectedStaged = Staged.FirstOrDefault(f => f.Path == path);
            if (SelectedStaged is not null)
                _ = LoadWorktreeDiffAsync(SelectedStaged, DiffKind.Index);
            else if (SelectedUnstaged is null)
                _ = ShowWorkingTreeDiffAsync();
            return;
        }

        SelectedUnstaged = Unstaged.FirstOrDefault(f => f.Path == path);
        if (SelectedUnstaged is not null)
            _ = LoadWorktreeDiffAsync(SelectedUnstaged, DiffKind.WorkTree);
        else
            _ = ShowWorkingTreeDiffAsync();
    }

    [RelayCommand]
    private Task CommitAsync()
    {
        if (ConflictCount > 0)
        {
            ErrorMessage = $"Cannot commit: {ConflictCount} file(s) still have conflicts. Resolve them first.";
            StatusMessage = "Finish conflict resolution before committing.";
            return Task.CompletedTask;
        }

        if (string.IsNullOrWhiteSpace(CommitMessage))
        {
            ErrorMessage = "Commit message is required.";
            return Task.CompletedTask;
        }

        var message = CommitMessage;
        var amend = AmendCommit;
        _pendingStatus = amend ? "Amended the last commit." : null;
        return MutateAsync(async r =>
        {
            await r.CommitAsync(message, amend);
            _amendPrefill = null;
            AmendCommit = false;
            CommitMessage = "";
        });
    }

    [RelayCommand]
    private async Task LoadMoreCommitsAsync()
    {
        if (_repo is null || IsLoadingMoreCommits || !HasMoreCommits)
            return;

        IsLoadingMoreCommits = true;
        _historyLimit += HistoryPageSize;
        _repo.HistoryLimit = _historyLimit;
        _keepCommitScroll = true;
        try
        {
            await RefreshAsync();
        }
        finally
        {
            _keepCommitScroll = false;
            IsLoadingMoreCommits = false;
        }
    }

    private async Task<bool> ConfirmAsync(string title, string message, string confirmLabel)
    {
        if (Host is null)
            return false;
        var dialog = new ConfirmViewModel(title, message, confirmLabel);
        await new ConfirmWindow { DataContext = dialog }.ShowDialog(Host);
        return dialog.Confirmed;
    }

    private IReadOnlyList<string> RemoteNames() =>
        _remotes.Select(r => r.Name).Distinct(StringComparer.Ordinal).ToList();

    private string? DefaultRemote()
    {
        var names = RemoteNames();
        return names.FirstOrDefault(n => n == "origin") ?? names.FirstOrDefault();
    }

    [RelayCommand]
    private Task FetchAsync() => MutateAsync(async r =>
        _pendingStatus = await r.FetchAsync());

    [RelayCommand]
    private Task PullAsync() => MutateAsync(async r =>
        _pendingStatus = await r.PullAsync());

    [RelayCommand]
    private Task PushAsync() => MutateAsync(async r =>
        _pendingStatus = await r.PushAsync());

    [RelayCommand]
    private async Task ForcePushAsync()
    {
        if (_repo is null)
            return;
        if (IsDetached)
        {
            ErrorMessage = "Check out a branch before force pushing.";
            return;
        }

        var target = !string.IsNullOrWhiteSpace(UpstreamName)
            ? UpstreamName
            : ConfiguredPushTarget.TrimStart('\u2192', ' ');
        var where = string.IsNullOrWhiteSpace(target) ? "its remote" : target;
        var ok = await ConfirmAsync(
            "Force Push",
            $"Force push {CurrentBranch} to {where}?\n\nThis replaces the remote branch with your local one. " +
            "It uses --force-with-lease, so Git refuses if someone else pushed commits you have not fetched yet.",
            "Force push");
        if (!ok)
            return;

        await MutateAsync(async r => _pendingStatus = await r.PushAsync(forceWithLease: true));
    }

    [RelayCommand]
    private Task CreateBranchAsync()
    {
        if (string.IsNullOrWhiteSpace(NewBranchName))
        {
            ErrorMessage = "Enter a branch name.";
            return Task.CompletedTask;
        }

        var name = NewBranchName.Trim();
        return MutateAsync(async r =>
        {
            await r.CreateBranchAsync(name, SelectedCommit?.Sha);
            NewBranchName = "";
        });
    }

    [RelayCommand]
    private Task CheckoutLocalAsync()
    {
        if (SelectedLocalBranch is null)
            return Task.CompletedTask;
        return MutateAsync(r => r.CheckoutAsync(SelectedLocalBranch.Name));
    }

    [RelayCommand]
    private Task DeleteLocalBranchAsync()
    {
        if (SelectedLocalBranch is null)
        {
            ErrorMessage = "Select a local branch first.";
            return Task.CompletedTask;
        }

        if (SelectedLocalBranch.IsCurrent)
        {
            ErrorMessage = "Switch off this branch before deleting it.";
            return Task.CompletedTask;
        }

        return MutateAsync(r => r.DeleteBranchAsync(SelectedLocalBranch.Name, force: true));
    }

    [RelayCommand]
    private async Task RenameLocalBranchAsync()
    {
        if (SelectedLocalBranch is null)
        {
            ErrorMessage = "Select a local branch first.";
            return;
        }

        if (Host is null)
            return;

        var branch = SelectedLocalBranch;
        var dialog = new RenameBranchViewModel(branch.Name);
        var window = new RenameBranchWindow { DataContext = dialog };
        await window.ShowDialog(Host);
        if (!dialog.Confirmed || string.IsNullOrWhiteSpace(dialog.ConfirmedName))
            return;

        _pendingStatus = $"Renamed {branch.Name} to {dialog.ConfirmedName}.";
        await MutateAsync(r => r.RenameBranchAsync(branch.Name, dialog.ConfirmedName));
    }

    [RelayCommand]
    private async Task SetPushTargetAsync()
    {
        if (SelectedLocalBranch is null)
        {
            ErrorMessage = "Select a local branch first.";
            return;
        }

        if (Host is null)
            return;

        if (_remotes.Count == 0)
        {
            ErrorMessage = "This repository has no remotes, so a push target cannot be set.";
            return;
        }

        var branch = SelectedLocalBranch;
        var current = BranchPush.FromUpstream(branch.Upstream, _remotes);
        var dialog = new SetPushTargetViewModel(branch, _remotes, _branches, current);
        var window = new SetPushTargetWindow { DataContext = dialog };
        await window.ShowDialog(Host);
        if (!dialog.Confirmed || (dialog.SelectedRemote is null && !dialog.ClearTarget))
            return;

        if (dialog.ClearTarget)
        {
            if (string.IsNullOrWhiteSpace(branch.Upstream))
            {
                StatusMessage = $"{branch.Name} has no push target.";
                return;
            }

            _pendingStatus = $"Cleared the push target for {branch.Name}.";
            await MutateAsync(r => r.UnsetUpstreamAsync(branch.Name));
            return;
        }

        var remote = dialog.SelectedRemote!.Remote;
        var remoteBranch = dialog.RemoteBranch.Trim();
        _pendingStatus = $"Push target for {branch.Name} is {remote.Name}/{remoteBranch}.";
        await MutateAsync(r => r.SetUpstreamAsync(branch.Name, remote.Name, remoteBranch));
    }

    [RelayCommand]
    private Task CreateLocalPullRequestAsync() => CreatePullRequestAsync(SelectedLocalBranch);

    [RelayCommand]
    private Task CheckoutRemoteAsync()
    {
        if (SelectedRemoteBranch is null)
            return Task.CompletedTask;
        return CheckoutRemoteRefAsync(SelectedRemoteBranch.Name);
    }

    [RelayCommand]
    private Task CreateRemotePullRequestAsync() => CreatePullRequestAsync(SelectedRemoteBranch);

    private async Task CreatePullRequestAsync(BranchRef? branch)
    {
        if (branch is null)
        {
            ErrorMessage = "Select a branch first.";
            return;
        }

        if (Host is null)
            return;

        if (_remotes.Count == 0)
        {
            ErrorMessage = "This repository has no remotes, so a pull request cannot be opened.";
            return;
        }

        var remotes = new List<PullRequestRemoteChoice>();
        foreach (var remote in _remotes)
        {
            if (!PullRequestUrls.TryParse(remote.FetchUrl, out var hosted))
                continue;
            remotes.Add(new PullRequestRemoteChoice
            {
                Remote = remote,
                Hosted = hosted,
                Label = $"{remote.Name} ({hosted.Display})"
            });
        }

        if (remotes.Count == 0)
        {
            ErrorMessage = "None of this repository's remotes map to a pull request page.";
            return;
        }

        var source = PullRequestUrls.SourceBranchName(branch, _remotes);
        var destinations = PullRequestUrls.DestinationBranches(_branches, source, _remotes);
        var preferredRemote = PullRequestUrls.SuggestRemote(_remotes, branch);
        var selectedRemote = remotes.FirstOrDefault(r =>
                                 preferredRemote is not null
                                 && r.Remote.Name.Equals(preferredRemote.Name, StringComparison.OrdinalIgnoreCase))
                             ?? remotes[0];
        var dialogVm = new CreatePullRequestViewModel(
            source,
            remotes,
            destinations,
            selectedRemote,
            PullRequestUrls.SuggestDestination(destinations));
        var window = new CreatePullRequestWindow { DataContext = dialogVm };
        await window.ShowDialog(Host);
        if (!dialogVm.Confirmed || dialogVm.CreateUrl is null)
            return;

        try
        {
            var opened = await Host.Launcher.LaunchUriAsync(new Uri(dialogVm.CreateUrl));
            if (!opened)
            {
                ErrorMessage = "Could not open the pull request page.";
                return;
            }

            StatusMessage = $"Opened pull request for {source}.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task CheckoutCommitAsync()
    {
        if (SelectedCommit is null || Host is null)
            return;

        var choices = CheckoutChoicesFor(SelectedCommit);
        var dialogVm = new CheckoutCommitViewModel(SelectedCommit, choices);
        var window = new CheckoutCommitWindow { DataContext = dialogVm };
        await window.ShowDialog(Host);
        if (!dialogVm.Confirmed || dialogVm.SelectedChoice is null)
            return;

        await CheckoutChoiceAsync(dialogVm.SelectedChoice);
    }

    [RelayCommand]
    private Task CheckoutChoiceAsync(CheckoutChoice? choice)
    {
        if (choice is null || string.IsNullOrWhiteSpace(choice.RefOrSha))
            return Task.CompletedTask;

        if (choice.IsDetached)
        {
            _pendingStatus = $"Checked out {ShortSha(choice.RefOrSha)} (detached).";
            return MutateAsync(r => r.CheckoutAsync(choice.RefOrSha));
        }

        if (choice.IsRemote)
            return CheckoutRemoteRefAsync(choice.RefOrSha);

        _pendingStatus = $"Checked out {choice.RefOrSha}.";
        return MutateAsync(r => r.CheckoutAsync(choice.RefOrSha));
    }

    private async Task CheckoutRemoteRefAsync(string remoteRef)
    {
        var plan = RemoteCheckout.For(remoteRef, _branches, Commits);
        switch (plan.Kind)
        {
            case RemoteCheckoutKind.CreateLocal:
                _pendingStatus = $"Checked out {plan.LocalName} from {plan.RemoteRef}.";
                await MutateAsync(r => r.CreateBranchAsync(plan.LocalName, plan.RemoteRef));
                return;
            case RemoteCheckoutKind.CheckoutLocal:
                _pendingStatus = $"Checked out {plan.LocalName}.";
                await MutateAsync(r => r.CheckoutAsync(plan.LocalName));
                return;
            case RemoteCheckoutKind.Conflict:
                await ResolveRemoteCheckoutConflictAsync(plan);
                return;
        }
    }

    private async Task ResolveRemoteCheckoutConflictAsync(RemoteCheckoutPlan plan)
    {
        if (Host is null)
            return;

        var dialogVm = new RemoteCheckoutConflictViewModel(plan);
        var window = new RemoteCheckoutConflictWindow { DataContext = dialogVm };
        await window.ShowDialog(Host);
        if (!dialogVm.Confirmed || dialogVm.SelectedOption is null)
            return;

        switch (dialogVm.SelectedOption.Action)
        {
            case RemoteCheckoutConflictAction.ReplaceLocal:
                _pendingStatus = $"Checked out {plan.LocalName} from {plan.RemoteRef} (replaced local).";
                await MutateAsync(r => r.CheckoutOrResetBranchAsync(plan.LocalName, plan.RemoteRef));
                return;
            case RemoteCheckoutConflictAction.CheckoutLocal:
                _pendingStatus = $"Checked out {plan.LocalName}.";
                await MutateAsync(r => r.CheckoutAsync(plan.LocalName));
                return;
            case RemoteCheckoutConflictAction.DetachAtRemote:
                _pendingStatus = $"Checked out {plan.RemoteRef} (detached).";
                await MutateAsync(r => r.CheckoutAsync(plan.RemoteRef));
                return;
        }
    }

    public IReadOnlyList<CheckoutChoice> CheckoutChoicesFor(CommitNode? commit) =>
        CheckoutTargets.ForCommit(commit?.Sha, _branches);

    private static string ShortSha(string sha) => sha.Length >= 7 ? sha[..7] : sha;

    [RelayCommand]
    private async Task ResetToCommitAsync()
    {
        if (SelectedCommit is null)
            return;

        if (IsDetached)
        {
            ErrorMessage = "Checkout a branch before resetting. Reset moves the current branch pointer.";
            return;
        }

        if (Host is null)
            return;

        var dialogVm = new ResetCommitViewModel(CurrentBranch, SelectedCommit);
        var window = new ResetCommitWindow { DataContext = dialogVm };
        await window.ShowDialog(Host);
        if (!dialogVm.Confirmed)
            return;

        var commit = SelectedCommit;
        var mode = dialogVm.SelectedMode.Mode;
        _pendingStatus = $"Reset {CurrentBranch} to {commit.ShortSha} ({mode.ToString().ToLowerInvariant()}).";
        await MutateAsync(r => r.ResetAsync(commit.Sha, mode));
        if (string.IsNullOrWhiteSpace(ErrorMessage))
            RevealCommit(commit.Sha);
    }

    [RelayCommand]
    private Task CherryPickCommitAsync() =>
        CherryPickSelectedAsync(includeCommitId: false, noCommit: false);

    [RelayCommand]
    private Task CherryPickCommitWithIdAsync() =>
        CherryPickSelectedAsync(includeCommitId: true, noCommit: false);

    [RelayCommand]
    private Task CherryPickCommitNoCommitAsync() =>
        CherryPickSelectedAsync(includeCommitId: false, noCommit: true);

    private Task CherryPickSelectedAsync(bool includeCommitId, bool noCommit)
    {
        if (SelectedCommit is null)
            return Task.CompletedTask;

        var commit = SelectedCommit;
        var options = new CherryPickOptions
        {
            IncludeCommitId = includeCommitId,
            NoCommit = noCommit
        };
        _pendingStatus = noCommit
            ? $"Applied {commit.ShortSha} without committing."
            : includeCommitId
                ? $"Cherry-picked {commit.ShortSha} (recorded origin)."
                : $"Cherry-picked {commit.ShortSha}.";
        return MutateAsync(r => r.CherryPickAsync(commit.Sha, options));
    }

    [RelayCommand]
    private Task CheckoutTagAsync()
    {
        if (SelectedTag is null)
            return Task.CompletedTask;
        return MutateAsync(r => r.CheckoutAsync(SelectedTag.Name));
    }

    [RelayCommand]
    private async Task CreateTagAsync()
    {
        if (SelectedCommit is null || Host is null)
            return;

        var commit = SelectedCommit;
        var dialog = new CreateTagViewModel(commit, _tags.Select(t => t.Name), RemoteNames());
        await new CreateTagWindow { DataContext = dialog }.ShowDialog(Host);
        if (!dialog.Confirmed)
            return;

        var name = dialog.ConfirmedName;
        var message = dialog.ConfirmedMessage;
        var pushTo = dialog.PushToRemote ? dialog.SelectedRemote : null;
        _pendingStatus = $"Created tag {name} at {commit.ShortSha}.";
        await MutateAsync(async r =>
        {
            await r.CreateTagAsync(name, commit.Sha, message);
            if (pushTo is not null)
                _pendingStatus = await r.PushTagAsync(pushTo, name);
        });
    }

    [RelayCommand]
    private Task PushTagAsync()
    {
        if (SelectedTag is null)
            return Task.CompletedTask;

        var remote = DefaultRemote();
        if (remote is null)
        {
            ErrorMessage = "This repository has no remote to push the tag to.";
            return Task.CompletedTask;
        }

        var name = SelectedTag.Name;
        return MutateAsync(async r => _pendingStatus = await r.PushTagAsync(remote, name));
    }

    [RelayCommand]
    private async Task DeleteTagAsync()
    {
        if (SelectedTag is null)
            return;

        var name = SelectedTag.Name;
        if (!await ConfirmAsync("Delete Tag",
                $"Delete the local tag {name}?\n\nThe tag stays on any remote it was pushed to.", "Delete"))
            return;

        _pendingStatus = $"Deleted tag {name}.";
        await MutateAsync(r => r.DeleteTagAsync(name));
    }

    [RelayCommand]
    private async Task DeleteRemoteTagAsync()
    {
        if (SelectedTag is null)
            return;

        var remote = DefaultRemote();
        if (remote is null)
        {
            ErrorMessage = "This repository has no remote.";
            return;
        }

        var name = SelectedTag.Name;
        if (!await ConfirmAsync("Delete Remote Tag",
                $"Delete the tag {name} from {remote}?\n\nThis changes the shared remote for everyone. Your local tag is kept.",
                "Delete from remote"))
            return;

        await MutateAsync(async r => _pendingStatus = await r.DeleteRemoteTagAsync(remote, name));
    }

    [RelayCommand]
    private async Task CopyCommitShaAsync()
    {
        if (SelectedCommit is null || Host?.Clipboard is null)
            return;

        await Host.Clipboard.SetTextAsync(SelectedCommit.Sha);
        StatusMessage = $"Copied {SelectedCommit.Sha}.";
    }

    [RelayCommand]
    private Task MergeCommitAsync()
    {
        if (SelectedCommit is null)
            return Task.CompletedTask;

        var commit = SelectedCommit;
        _pendingStatus = string.IsNullOrWhiteSpace(CurrentBranch) || IsDetached
            ? $"Merged {commit.ShortSha}."
            : $"Merged {commit.ShortSha} into {CurrentBranch}.";
        return MutateAsync(r => r.MergeAsync(commit.Sha));
    }

    [RelayCommand]
    private Task MergeSelectedAsync()
    {
        var name = SelectedLocalBranch?.Name ?? SelectedRemoteBranch?.Name;
        if (name is null)
        {
            ErrorMessage = "Select a branch to merge.";
            return Task.CompletedTask;
        }

        return MutateAsync(r => r.MergeAsync(name));
    }

    [RelayCommand]
    private Task RebaseSelectedAsync()
    {
        var name = SelectedLocalBranch?.Name ?? SelectedRemoteBranch?.Name;
        if (name is null)
        {
            ErrorMessage = "Select a branch to rebase onto.";
            return Task.CompletedTask;
        }

        return MutateAsync(r => r.RebaseAsync(name));
    }

    [RelayCommand]
    private async Task StashSaveAsync()
    {
        var files = CurrentWorkingFiles();
        if (files.Count == 0)
        {
            ErrorMessage = "Nothing to stash.";
            return;
        }

        var pick = await ShowStashPickAsync(
            "Stash changes",
            "Choose a name and the files to stash. Unselected files stay in the working tree.",
            "Stash",
            files,
            showMessage: true);
        if (pick is null)
            return;

        var name = string.IsNullOrWhiteSpace(pick.Message) ? null : pick.Message.Trim();
        _pendingStatus = name is null
            ? $"Stashed {DescribeFiles(pick.SelectedPaths.Count)}."
            : $"Stashed {DescribeFiles(pick.SelectedPaths.Count)} as “{name}”.";
        await MutateAsync(r => r.StashSaveAsync(name, pick.SelectedPaths));
    }

    [RelayCommand]
    private async Task StashApplyAsync()
    {
        if (SelectedStash is null || _repo is null)
            return;

        IReadOnlyList<FileChange> files;
        try
        {
            IsBusy = true;
            ErrorMessage = "";
            files = await _repo.GetStashFilesAsync(SelectedStash.Index);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return;
        }
        finally
        {
            IsBusy = false;
        }

        var pick = await ShowStashPickAsync(
            "Get stash changes",
            "Select the files to bring back from this stash. The stash itself is kept.",
            "Get changes",
            files,
            showMessage: false);
        if (pick is null)
            return;

        var stash = SelectedStash;
        _pendingStatus = $"Brought {DescribeFiles(pick.SelectedPaths.Count)} from {stash.Selector}.";
        await MutateAsync(r => r.StashApplyAsync(stash.Index, pick.SelectedPaths));
    }

    [RelayCommand]
    private Task StashDropAsync()
    {
        if (SelectedStash is null)
            return Task.CompletedTask;
        return MutateAsync(r => r.StashDropAsync(SelectedStash.Index));
    }

    [RelayCommand]
    private async Task SwitchWorktreeAsync()
    {
        if (SelectedWorktree is null || SelectedWorktree.IsCurrent)
            return;
        await OpenRepositoryAsync(SelectedWorktree.Path, bumpRecent: false);
    }

    [RelayCommand]
    private async Task ImportWorktreeChangesAsync()
    {
        if (SelectedWorktree is null || SelectedWorktree.IsCurrent)
        {
            ErrorMessage = "Select another worktree to bring changes from.";
            return;
        }

        if (_repo is null)
            return;

        WorktreeImportPreview preview;
        try
        {
            IsBusy = true;
            ErrorMessage = "";
            preview = await _repo.GetWorktreeImportPreviewAsync(SelectedWorktree);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return;
        }
        finally
        {
            IsBusy = false;
        }

        WorktreeImportSelection? selection = null;
        if (Host is not null)
        {
            var dialogVm = new WorktreeImportViewModel(preview);
            var window = new WorktreeImportWindow { DataContext = dialogVm };
            await window.ShowDialog(Host);
            if (!dialogVm.Confirmed)
                return;
            selection = dialogVm.ToSelection();
            if (selection.IsEmpty)
                return;
        }

        var source = SelectedWorktree;
        _pendingStatus = selection is null || selection.MergeBranch
            ? $"Merged {source.Branch ?? source.FolderName} into the current branch."
            : $"Brought {DescribeImport(selection)} from {source.FolderName}.";
        await MutateAsync(r => r.ImportChangesFromWorktreeAsync(source, selection));
    }

    private static string DescribeImport(WorktreeImportSelection selection)
    {
        var parts = new List<string>();
        if (selection.MergeBranch)
            parts.Add("the branch");
        if (selection.FilePaths.Count == 1)
            parts.Add("1 file");
        else if (selection.FilePaths.Count > 1)
            parts.Add($"{selection.FilePaths.Count} files");
        return parts.Count == 0 ? "nothing" : string.Join(" and ", parts);
    }

    [RelayCommand]
    private Task RemoveWorktreeAsync()
    {
        if (SelectedWorktree is null)
        {
            ErrorMessage = "Select a worktree first.";
            return Task.CompletedTask;
        }

        if (!SelectedWorktree.CanRemove)
        {
            ErrorMessage = "The current or main worktree cannot be removed.";
            return Task.CompletedTask;
        }

        return MutateAsync(r => r.RemoveWorktreeAsync(SelectedWorktree));
    }

    [RelayCommand]
    private Task ContinueMergeAsync() => MutateAsync(r => r.ContinueMergeAsync());

    [RelayCommand]
    private Task AbortMergeAsync() => MutateAsync(r => r.AbortMergeAsync());

    [RelayCommand]
    private Task ContinueRebaseAsync() => MutateAsync(r => r.ContinueRebaseAsync());

    [RelayCommand]
    private Task AbortRebaseAsync() => MutateAsync(r => r.AbortRebaseAsync());

    [RelayCommand]
    private Task TakeOursAsync()
    {
        if (SelectedConflict is null)
            return Task.CompletedTask;
        return MutateAsync(r => r.TakeOursAsync(SelectedConflict.Path));
    }

    [RelayCommand]
    private Task TakeTheirsAsync()
    {
        if (SelectedConflict is null)
            return Task.CompletedTask;
        return MutateAsync(r => r.TakeTheirsAsync(SelectedConflict.Path));
    }

    [RelayCommand]
    private Task MarkResolvedAsync()
    {
        if (SelectedConflict is null)
            return Task.CompletedTask;
        return MutateAsync(r => r.MarkResolvedAsync(SelectedConflict.Path));
    }

    [RelayCommand]
    private async Task SaveConflictFileAsync()
    {
        if (_repo is null || SelectedConflict is null)
            return;
        await _repo.WriteWorkingFileAsync(SelectedConflict.Path, ConflictFileText);
        StatusMessage = "Wrote conflict file. Mark resolved when finished editing.";
    }

    private async Task LoadWorktreeDiffAsync(FileChange file, DiffKind kind)
    {
        if (_repo is null)
            return;
        ShowConflictEditor = false;
        ActiveDiffKind = kind;
        DiffHeader = kind == DiffKind.Index ? $"Staged • {file.DisplayPath}" : $"Unstaged • {file.DisplayPath}";
        var text = await _repo.GetDiffAsync(new DiffRequest { Kind = kind, Path = file.Path });
        if (string.IsNullOrWhiteSpace(text) && kind == DiffKind.WorkTree && file.IndexStatus == FileChangeKind.Untracked)
        {
            text = await _repo.ReadWorkingFileAsync(file.Path);
            SetDiffLines(DiffLineParser.ParseNewFile(text));
            return;
        }

        SetDiffLines(DiffLineParser.Parse(text));
    }

    private async Task LoadConflictFileAsync(FileChange file)
    {
        if (_repo is null)
            return;
        ShowConflictEditor = true;
        ActiveDiffKind = null;
        DiffHeader = $"Conflict • {file.DisplayPath}";
        ConflictFileText = await _repo.ReadWorkingFileAsync(file.Path);
        SetDiffLines(DiffLineParser.Parse(ConflictFileText));
    }

    private async Task LoadCommitAsync(CommitNode commit)
    {
        if (_repo is null)
            return;
        ShowConflictEditor = false;
        SetRevisionHeader("CHANGED IN COMMIT", commit.ShortSha, commit.Subject);
        var files = await _repo.GetCommitFilesAsync(commit.Sha);
        Replace(CommitFiles, files);
        SelectedCommitFile = files.Count > 0 ? files[0] : null;
        if (SelectedCommitFile is null)
        {
            DiffHeader = $"{commit.ShortSha} • no file changes";
            ActiveDiffKind = DiffKind.Commit;
            SetDiffLines([]);
        }
    }

    private async Task LoadStashAsync(StashEntry stash)
    {
        if (_repo is null)
            return;
        ShowConflictEditor = false;
        SetRevisionHeader("CHANGED IN STASH", stash.DisplayLabel, stash.Message);
        var files = await _repo.GetStashFilesAsync(stash.Index);
        Replace(CommitFiles, files);
        SelectedCommitFile = files.Count > 0 ? files[0] : null;
        if (SelectedCommitFile is null)
        {
            DiffHeader = $"{stash.Selector} • no file changes";
            ActiveDiffKind = DiffKind.Stash;
            SetDiffLines([]);
        }
    }

    private async Task ShowWorkingTreeDiffAsync()
    {
        Replace(CommitFiles, []);
        if (SelectedConflict is not null)
        {
            await LoadConflictFileAsync(SelectedConflict);
            return;
        }

        if (SelectedUnstaged is not null)
        {
            await LoadWorktreeDiffAsync(SelectedUnstaged, DiffKind.WorkTree);
            return;
        }

        if (SelectedStaged is not null)
        {
            await LoadWorktreeDiffAsync(SelectedStaged, DiffKind.Index);
            return;
        }

        ShowConflictEditor = false;
        DiffHeader = "Working tree";
        ActiveDiffKind = null;
        SetDiffLines([]);
    }

    private async Task LoadCommitFileDiffAsync(CommitNode commit, FileChange file)
    {
        if (_repo is null)
            return;
        ShowConflictEditor = false;
        ActiveDiffKind = DiffKind.Commit;
        DiffHeader = $"{commit.ShortSha} • {file.DisplayPath}";
        var text = await _repo.GetDiffAsync(new DiffRequest { Kind = DiffKind.Commit, CommitSha = commit.Sha, Path = file.Path });
        SetDiffLines(DiffLineParser.Parse(text));
    }

    private async Task LoadStashFileDiffAsync(StashEntry stash, FileChange file)
    {
        if (_repo is null)
            return;
        ShowConflictEditor = false;
        ActiveDiffKind = DiffKind.Stash;
        DiffHeader = $"{stash.Selector} • {file.DisplayPath}";
        var text = await _repo.GetDiffAsync(new DiffRequest { Kind = DiffKind.Stash, StashIndex = stash.Index, Path = file.Path });
        if (string.IsNullOrWhiteSpace(text) && file.IndexStatus == FileChangeKind.Untracked)
        {
            SetDiffLines([]);
            return;
        }

        SetDiffLines(DiffLineParser.Parse(text));
    }

    private void SetRevisionHeader(string heading, string sha, string subject)
    {
        RevisionFilesHeading = heading;
        RevisionFilesSha = sha;
        RevisionFilesSubject = subject;
    }

    private IReadOnlyList<FileChange> CurrentWorkingFiles() =>
        Unstaged.Concat(Staged)
            .GroupBy(f => f.Path, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();

    private async Task<StashPickViewModel?> ShowStashPickAsync(
        string title,
        string subtitle,
        string confirmText,
        IReadOnlyList<FileChange> files,
        bool showMessage)
    {
        var dialogVm = new StashPickViewModel(title, subtitle, confirmText, files, showMessage);
        if (Host is null)
            return dialogVm.CanConfirm ? dialogVm : null;

        var window = new StashPickWindow { DataContext = dialogVm };
        await window.ShowDialog(Host);
        return dialogVm.Confirmed && dialogVm.CanConfirm ? dialogVm : null;
    }

    private static string DescribeFiles(int count) =>
        count == 1 ? "1 file" : $"{count} files";

    private void SetDiffLines(IEnumerable<DiffLine> lines)
    {
        var list = lines as IList<DiffLine> ?? lines.ToList();
        Replace(DiffLines, list);
        RemovedLineCount = list.Count(l => l.Kind == DiffLineKind.Removed);
        AddedLineCount = list.Count(l => l.Kind == DiffLineKind.Added);
        SetDiffLineSelection([]);
    }

    public IReadOnlyList<DiffLine> SetDiffLineSelection(IEnumerable<DiffLine> lines)
    {
        var expanded = SelectedDiffPatch.ExpandSelection(DiffLines, lines).ToList();
        _diffLineSelection = expanded;
        SelectedDiffChangeCount = expanded.Count;
        return expanded;
    }

    private async Task MutateAsync(Func<IGitRepository, Task> action)
    {
        if (_repo is null)
            return;
        _suppressWatch = true;
        var gate = ++_watchGate;
        try
        {
            IsBusy = true;
            ErrorMessage = "";
            await action(_repo);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            _preserveError = true;
            try { await RefreshAsync(); } catch { /* keep original error */ }
        }
        finally
        {
            _ = ReleaseWatchSuppressionAsync(gate);
            IsBusy = false;
        }
    }

    private async Task ReleaseWatchSuppressionAsync(int gate)
    {
        await Task.Delay(900);
        if (gate == _watchGate)
            _suppressWatch = false;
    }

    private string? ConsumePendingStatus()
    {
        var pending = _pendingStatus;
        _pendingStatus = null;
        if (string.IsNullOrWhiteSpace(pending))
            return null;
        var compact = string.Join("  •  ", pending.Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return compact.Length <= 280 ? compact : compact[..277] + "...";
    }

    private string DefaultStatus(RepositorySnapshot snapshot)
    {
        var parts = new List<string> { snapshot.CurrentBranch };
        if (snapshot.Sync.HasAhead)
            parts.Add($"{snapshot.Sync.Ahead} to push");
        if (snapshot.Sync.HasBehind)
            parts.Add($"{snapshot.Sync.Behind} to pull");
        else if (snapshot.Sync.IsInSync)
            parts.Add("in sync");
        else if (!snapshot.Sync.HasUpstream && !snapshot.IsDetached)
        {
            var current = snapshot.Branches.FirstOrDefault(b => b.IsCurrent && !b.IsRemote);
            parts.Add(string.IsNullOrWhiteSpace(current?.Upstream)
                ? "no upstream"
                : $"pushes to {current.Upstream}");
        }
        var conflicts = snapshot.Changes.Count(c => c.IsConflict);
        if (conflicts > 0)
            parts.Add($"{conflicts} conflicts");
        parts.Add($"{snapshot.Changes.Count} changed");
        parts.Add($"{snapshot.Commits.Count} commits");
        return string.Join("  •  ", parts);
    }

    public void SetUnstagedSelection(IEnumerable<FileChange> files) =>
        _unstagedSelection = files.Select(f => f.Path).Distinct().ToList();

    public void SetStagedSelection(IEnumerable<FileChange> files) =>
        _stagedSelection = files.Select(f => f.Path).Distinct().ToList();

    [RelayCommand]
    private void OpenUnstagedFileLocation() => OpenFileLocation(SelectedUnstaged);

    [RelayCommand]
    private void OpenStagedFileLocation() => OpenFileLocation(SelectedStaged);

    [RelayCommand]
    private void OpenCommitFileLocation() => OpenFileLocation(SelectedCommitFile);

    public void OpenWorkingFile(FileChange? file)
    {
        if (file is null || _repo is null)
            return;

        var full = Path.GetFullPath(Path.Combine(_repo.WorkingDirectory, file.Path.Replace('/', Path.DirectorySeparatorChar)));
        var root = Path.GetFullPath(_repo.WorkingDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            ErrorMessage = "That path is outside the repository.";
            return;
        }

        if (!File.Exists(full))
        {
            ErrorMessage = file.IndexStatus == FileChangeKind.Deleted || file.WorkTreeStatus == FileChangeKind.Deleted
                ? "That file was deleted, so it cannot be opened."
                : "That file is not on disk.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = full,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private void OpenFileLocation(FileChange? file)
    {
        if (file is null || _repo is null)
            return;

        var full = Path.GetFullPath(Path.Combine(_repo.WorkingDirectory, file.Path.Replace('/', Path.DirectorySeparatorChar)));
        var root = Path.GetFullPath(_repo.WorkingDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            ErrorMessage = "That path is outside the repository.";
            return;
        }

        if (!File.Exists(full) && !Directory.Exists(full))
        {
            ErrorMessage = file.IndexStatus == FileChangeKind.Deleted || file.WorkTreeStatus == FileChangeKind.Deleted
                ? $"'{file.Path}' was deleted and does not exist on disk."
                : $"'{file.Path}' does not exist on disk.";
            return;
        }

        try
        {
            var startInfo = OperatingSystem.IsWindows()
                ? new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{full}\"",
                    UseShellExecute = true
                }
                : new ProcessStartInfo
                {
                    FileName = Path.GetDirectoryName(full) ?? _repo.WorkingDirectory,
                    UseShellExecute = true
                };

            Process.Start(startInfo)?.Dispose();
            ErrorMessage = "";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private static IEnumerable<string> SelectedFilePaths(IReadOnlyList<string> selected, FileChange? fallback)
    {
        if (selected.Count > 0)
            return selected;
        return fallback is not null ? [fallback.Path] : [];
    }

    private static void ReplaceTree(ObservableCollection<RefTreeNode> target, IEnumerable<RefTreeNode> items)
    {
        target.Clear();
        foreach (var item in items)
            target.Add(item);
    }

    /// <summary>
    /// Updates rows in place and appends new ones, so the list keeps its scroll
    /// position instead of jumping back to the top after a Clear.
    /// </summary>
    private static void SyncInPlace<T>(ObservableCollection<T> target, IReadOnlyList<T> items)
    {
        var shared = Math.Min(target.Count, items.Count);
        for (var i = 0; i < shared; i++)
            target[i] = items[i];
        while (target.Count > items.Count)
            target.RemoveAt(target.Count - 1);
        for (var i = shared; i < items.Count; i++)
            target.Add(items[i]);
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
            target.Add(item);
    }
}
