using GitTree.Core;
using GitTree.Git.Cli;
using GitTree.Git.LibGit2;

namespace GitTree.Core.Tests;

public class GitCliRepositoryTests
{
    [Fact]
    public async Task StageCommitAndStatusRoundTrip()
    {
        var root = CreateTempRepo();
        try
        {
            var file = Path.Combine(root, "readme.txt");
            await File.WriteAllTextAsync(file, "hello\n");

            using var repo = new GitCliRepository(root);
            var before = await repo.RefreshAsync();
            Assert.Contains(before.Changes, c => c.Path == "readme.txt" && c.IndexStatus == FileChangeKind.Untracked);

            await repo.StageAsync(["readme.txt"]);
            await repo.CommitAsync("add readme");

            var after = await repo.RefreshAsync();
            Assert.DoesNotContain(after.Changes, c => c.Path == "readme.txt");
            Assert.Contains(after.Commits, c => c.Subject == "add readme");
            Assert.False(after.IsDetached);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task BranchStashAndDiff()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "one\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("first");

            await repo.CreateBranchAsync("feature");
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "two\n");
            await repo.StashSaveAsync("wip");

            var snap = await repo.RefreshAsync();
            Assert.Contains(snap.Branches, b => !b.IsRemote && b.Name == "feature" && b.IsCurrent);
            Assert.NotEmpty(snap.Stashes);

            await repo.StashApplyAsync(0);
            var diff = await repo.GetDiffAsync(new DiffRequest { Kind = DiffKind.WorkTree, Path = "a.txt" });
            Assert.Contains("-one", diff);
            Assert.Contains("+two", diff);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task StashSaveApplyAndShowSelectedFiles()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "keep.txt"), "keep\n");
            await File.WriteAllTextAsync(Path.Combine(root, "take.txt"), "base\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["keep.txt", "take.txt"]);
            await repo.CommitAsync("base");

            await File.WriteAllTextAsync(Path.Combine(root, "keep.txt"), "keep-changed\n");
            await File.WriteAllTextAsync(Path.Combine(root, "take.txt"), "take-changed\n");
            await File.WriteAllTextAsync(Path.Combine(root, "new.txt"), "untracked\n");
            await repo.StashSaveAsync("named-wip", ["take.txt", "new.txt"]);

            var afterSave = await repo.RefreshAsync();
            var stash = Assert.Single(afterSave.Stashes);
            Assert.Contains("named-wip", stash.Message);
            Assert.DoesNotContain("%1f", stash.DisplayLabel, StringComparison.Ordinal);
            Assert.DoesNotContain(stash.Sha, stash.DisplayLabel, StringComparison.Ordinal);
            Assert.Contains("named-wip", stash.DisplayLabel);
            Assert.Contains(" • ", stash.DisplayLabel);
            Assert.Contains(afterSave.Changes, c => c.Path == "keep.txt");
            Assert.DoesNotContain(afterSave.Changes, c => c.Path == "take.txt");
            Assert.DoesNotContain(afterSave.Changes, c => c.Path == "new.txt");

            var stashFiles = await repo.GetStashFilesAsync(0);
            Assert.Contains(stashFiles, f => f.Path == "take.txt");
            Assert.Contains(stashFiles, f => f.Path == "new.txt");
            Assert.DoesNotContain(stashFiles, f => f.Path == "keep.txt");

            var stashDiff = await repo.GetDiffAsync(new DiffRequest { Kind = DiffKind.Stash, StashIndex = 0, Path = "take.txt" });
            Assert.Contains("+take-changed", stashDiff);
            var untrackedDiff = await repo.GetDiffAsync(new DiffRequest { Kind = DiffKind.Stash, StashIndex = 0, Path = "new.txt" });
            Assert.Contains("+untracked", untrackedDiff);

            await repo.StashApplyAsync(0, ["new.txt"]);
            var afterApply = await repo.RefreshAsync();
            Assert.Contains(afterApply.Changes, c => c.Path == "new.txt");
            Assert.Equal("base\n", await File.ReadAllTextAsync(Path.Combine(root, "take.txt")));
            Assert.Equal("untracked\n", await File.ReadAllTextAsync(Path.Combine(root, "new.txt")));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task StashApplySelectedFilesKeepsUnrelatedLocalLines()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "script.txt"), "AAA\nBBB\nCCC\nDDD\nEEE\nFFF\nGGG\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["script.txt"]);
            await repo.CommitAsync("base");

            await File.WriteAllTextAsync(Path.Combine(root, "script.txt"), "AAA\nSTASHED\nCCC\nDDD\nEEE\nFFF\nGGG\n");
            await repo.StashSaveAsync("wip", ["script.txt"]);

            await File.WriteAllTextAsync(Path.Combine(root, "script.txt"), "AAA\nBBB\nCCC\nDDD\nEEE\nFFF\nLOCAL\n");
            await repo.StashApplyAsync(0, ["script.txt"]);

            var text = (await File.ReadAllTextAsync(Path.Combine(root, "script.txt"))).Replace("\r\n", "\n");
            Assert.Equal("AAA\nSTASHED\nCCC\nDDD\nEEE\nFFF\nLOCAL\n", text);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task StashApplyAllKeepsUnrelatedLocalLines()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "script.txt"), "AAA\nBBB\nCCC\nDDD\nEEE\nFFF\nGGG\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["script.txt"]);
            await repo.CommitAsync("base");

            await File.WriteAllTextAsync(Path.Combine(root, "script.txt"), "AAA\nSTASHED\nCCC\nDDD\nEEE\nFFF\nGGG\n");
            await repo.StashSaveAsync("wip");

            await File.WriteAllTextAsync(Path.Combine(root, "script.txt"), "AAA\nLOCAL\nCCC\nDDD\nEEE\nFFF\nWIP\n");
            await repo.StashApplyAsync(0);

            var text = (await File.ReadAllTextAsync(Path.Combine(root, "script.txt"))).Replace("\r\n", "\n");
            Assert.Equal("AAA\nSTASHED\nCCC\nDDD\nEEE\nFFF\nWIP\n", text);
            Assert.DoesNotContain((await repo.RefreshAsync()).Changes, c => c.IsConflict);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ListsWorktreesAndImportsCommitsAndUntracked()
    {
        var root = CreateTempRepo();
        var wt = Path.Combine(Path.GetTempPath(), "gittree-tests", Guid.NewGuid().ToString("N") + "-wt");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "base\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("base");
            Run(root, "branch", "other");
            Run(root, "worktree", "add", wt, "other");

            await File.WriteAllTextAsync(Path.Combine(wt, "a.txt"), "other\n");
            Run(wt, "add", "a.txt");
            Run(wt, "commit", "-m", "other change");
            await File.WriteAllTextAsync(Path.Combine(wt, "extra.txt"), "extra\n");

            var snap = await repo.RefreshAsync();
            Assert.True(snap.Worktrees.Count >= 2);
            Assert.Contains(snap.Worktrees, w => w.IsCurrent);
            var other = snap.Worktrees.Single(w => !w.IsCurrent);
            Assert.Equal("other", other.Branch);

            var preview = await repo.GetWorktreeImportPreviewAsync(other);
            Assert.Contains(preview.Commits, c => c.Subject == "other change");
            Assert.Contains(preview.Files, f => f.Path == "extra.txt");

            await repo.ImportChangesFromWorktreeAsync(other);

            Assert.True(other.CanRemove);
            Assert.False(snap.Worktrees.Single(w => w.IsCurrent).CanRemove);
            await repo.RemoveWorktreeAsync(other);
            var remaining = await repo.RefreshAsync();
            Assert.DoesNotContain(remaining.Worktrees, w => string.Equals(w.Path, other.Path, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            TryDelete(wt);
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ImportsOnlySelectedWorktreeFiles()
    {
        var root = CreateTempRepo();
        var wt = Path.Combine(Path.GetTempPath(), "gittree-tests", Guid.NewGuid().ToString("N") + "-wt");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "base\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("base");
            Run(root, "branch", "other");
            Run(root, "worktree", "add", wt, "other");

            await File.WriteAllTextAsync(Path.Combine(wt, "a.txt"), "other\n");
            Run(wt, "add", "a.txt");
            Run(wt, "commit", "-m", "other change");
            await File.WriteAllTextAsync(Path.Combine(wt, "keep.txt"), "keep\n");
            await File.WriteAllTextAsync(Path.Combine(wt, "skip.txt"), "skip\n");

            var snap = await repo.RefreshAsync();
            var other = snap.Worktrees.Single(w => !w.IsCurrent);
            await repo.ImportChangesFromWorktreeAsync(other, new WorktreeImportSelection
            {
                FilePaths = ["keep.txt"]
            });

            var after = await repo.RefreshAsync();
            Assert.True(File.Exists(Path.Combine(root, "keep.txt")));
            Assert.False(File.Exists(Path.Combine(root, "skip.txt")));
            Assert.Equal("base\n", (await File.ReadAllTextAsync(Path.Combine(root, "a.txt"))).Replace("\r\n", "\n"));
        }
        finally
        {
            TryDelete(wt);
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ImportsMarkdownAndJsonWhenBasesDiverge()
    {
        var root = CreateTempRepo();
        var wt = Path.Combine(Path.GetTempPath(), "gittree-tests", Guid.NewGuid().ToString("N") + "-wt");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "README.md"), "from main\n");
            await File.WriteAllTextAsync(Path.Combine(root, "config.json"), "{\n  \"name\": \"main\",\n  \"count\": 1\n}\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["README.md", "config.json"]);
            await repo.CommitAsync("main files");
            Run(root, "branch", "other");
            Run(root, "worktree", "add", wt, "other");

            await File.WriteAllTextAsync(Path.Combine(wt, "README.md"), "from other\n");
            await File.WriteAllTextAsync(Path.Combine(wt, "config.json"), "{\n  \"name\": \"other\",\n  \"count\": 1\n}\n");
            Run(wt, "add", "README.md", "config.json");
            Run(wt, "commit", "-m", "other files");
            await File.WriteAllTextAsync(Path.Combine(wt, "README.md"), "from other\nextra heading\n");
            await File.WriteAllTextAsync(Path.Combine(wt, "config.json"), "{\n  \"name\": \"other\",\n  \"count\": 1,\n  \"ok\": true\n}\n");

            var snap = await repo.RefreshAsync();
            var other = snap.Worktrees.Single(w => !w.IsCurrent);
            await repo.ImportChangesFromWorktreeAsync(other, new WorktreeImportSelection
            {
                FilePaths = ["README.md", "config.json"]
            });

            var after = await repo.RefreshAsync();
            Assert.DoesNotContain(after.Changes, c => c.IsConflict);

            var readme = (await File.ReadAllTextAsync(Path.Combine(root, "README.md"))).Replace("\r\n", "\n");
            var json = (await File.ReadAllTextAsync(Path.Combine(root, "config.json"))).Replace("\r\n", "\n");
            Assert.Equal("from main\nextra heading\n", readme);
            Assert.Equal("{\n  \"name\": \"main\",\n  \"count\": 1,\n  \"ok\": true\n}\n", json);
        }
        finally
        {
            TryDelete(wt);
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ImportsDifferentHunksWithoutConflict()
    {
        var root = CreateTempRepo();
        var wt = Path.Combine(Path.GetTempPath(), "gittree-tests", Guid.NewGuid().ToString("N") + "-wt");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "AAA\nBBB\nCCC\nDDD\nEEE\nFFF\nGGG\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("base");
            Run(root, "branch", "other");
            Run(root, "worktree", "add", wt, "other");

            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "CURRENT\nBBB\nCCC\nDDD\nEEE\nFFF\nGGG\n");
            await File.WriteAllTextAsync(Path.Combine(wt, "a.txt"), "AAA\nBBB\nCCC\nDDD\nEEE\nFFF\nOTHER\n");

            var snap = await repo.RefreshAsync();
            var other = snap.Worktrees.Single(w => !w.IsCurrent);
            await repo.ImportChangesFromWorktreeAsync(other, new WorktreeImportSelection
            {
                FilePaths = ["a.txt"]
            });

            var after = await repo.RefreshAsync();
            Assert.DoesNotContain(after.Changes, c => c.IsConflict);
            var text = (await File.ReadAllTextAsync(Path.Combine(root, "a.txt"))).Replace("\r\n", "\n");
            Assert.Equal("CURRENT\nBBB\nCCC\nDDD\nEEE\nFFF\nOTHER\n", text);
        }
        finally
        {
            TryDelete(wt);
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ImportsSameHunkTakesIncomingLine()
    {
        var root = CreateTempRepo();
        var wt = Path.Combine(Path.GetTempPath(), "gittree-tests", Guid.NewGuid().ToString("N") + "-wt");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "shared\nconflict\nshared\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("base");
            Run(root, "branch", "other");
            Run(root, "worktree", "add", wt, "other");

            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "shared\nours\nshared\n");
            await File.WriteAllTextAsync(Path.Combine(wt, "a.txt"), "shared\ntheirs\nshared\n");

            var snap = await repo.RefreshAsync();
            var other = snap.Worktrees.Single(w => !w.IsCurrent);
            await repo.ImportChangesFromWorktreeAsync(other, new WorktreeImportSelection
            {
                FilePaths = ["a.txt"]
            });

            var after = await repo.RefreshAsync();
            Assert.DoesNotContain(after.Changes, c => c.IsConflict);
            var text = (await File.ReadAllTextAsync(Path.Combine(root, "a.txt"))).Replace("\r\n", "\n");
            Assert.Equal("shared\ntheirs\nshared\n", text);
        }
        finally
        {
            TryDelete(wt);
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ImportMergeConflictsOnOverlappingCommits()
    {
        var root = CreateTempRepo();
        var wt = Path.Combine(Path.GetTempPath(), "gittree-tests", Guid.NewGuid().ToString("N") + "-wt");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "f.txt"), "base\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["f.txt"]);
            await repo.CommitAsync("base");
            Run(root, "branch", "other");
            Run(root, "worktree", "add", wt, "other");

            await File.WriteAllTextAsync(Path.Combine(wt, "f.txt"), "theirs\n");
            Run(wt, "add", "f.txt");
            Run(wt, "commit", "-m", "theirs");

            await File.WriteAllTextAsync(Path.Combine(root, "f.txt"), "ours\n");
            await repo.StageAsync(["f.txt"]);
            await repo.CommitAsync("ours");

            var snap = await repo.RefreshAsync();
            var other = snap.Worktrees.Single(w => !w.IsCurrent);
            await Assert.ThrowsAsync<GitException>(() => repo.ImportChangesFromWorktreeAsync(other, new WorktreeImportSelection
            {
                MergeBranch = true
            }));

            var after = await repo.RefreshAsync();
            Assert.True(after.Operation.IsMerging);
            Assert.Contains(after.Changes, c => c.IsConflict && c.Path == "f.txt");
            var text = (await File.ReadAllTextAsync(Path.Combine(root, "f.txt"))).Replace("\r\n", "\n");
            Assert.Contains("ours", text);
            Assert.Contains("theirs", text);
        }
        finally
        {
            TryDelete(wt);
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ResetSoftKeepsStagedAndWorktreeChanges()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "one\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("first");
            var first = (await repo.RefreshAsync()).HeadSha;

            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "two\n");
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("second");
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "three\n");
            await repo.StageAsync(["a.txt"]);

            await repo.ResetAsync(first, ResetMode.Soft);
            var after = await repo.RefreshAsync();
            Assert.Equal(first, after.HeadSha);
            Assert.False(after.IsDetached);
            Assert.Equal("main", after.CurrentBranch);
            Assert.Contains(after.Changes, c => c.Path == "a.txt" && c.IsStaged);
            Assert.Equal("three\n", (await File.ReadAllTextAsync(Path.Combine(root, "a.txt"))).Replace("\r\n", "\n"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task DiscardKeepsStagedThenUnstageKeepsWorktree()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "base\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("base");

            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "staged\n");
            await repo.StageAsync(["a.txt"]);
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "staged extra\n");

            await repo.DiscardAsync(["a.txt"]);
            var afterDiscard = await repo.RefreshAsync();
            var discarded = Assert.Single(afterDiscard.Changes, c => c.Path == "a.txt");
            Assert.True(discarded.IsStaged);
            Assert.False(discarded.IsUnstaged);
            Assert.Equal("staged\n", (await File.ReadAllTextAsync(Path.Combine(root, "a.txt"))).Replace("\r\n", "\n"));

            await repo.UnstageAsync(["a.txt"]);
            var afterUnstage = await repo.RefreshAsync();
            var unstaged = Assert.Single(afterUnstage.Changes, c => c.Path == "a.txt");
            Assert.False(unstaged.IsStaged);
            Assert.True(unstaged.IsUnstaged);
            Assert.Equal("staged\n", (await File.ReadAllTextAsync(Path.Combine(root, "a.txt"))).Replace("\r\n", "\n"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task StagesAndDiscardsSelectedDiffLines()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "keep\nold\nend\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("base");

            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "keep\nnew\nskip\nend\n");
            var diff = await repo.GetDiffAsync(new DiffRequest { Kind = DiffKind.WorkTree, Path = "a.txt" });
            var lines = DiffLineParser.Parse(diff);
            var addedNew = Assert.Single(lines, l => l.Kind == DiffLineKind.Added && l.DisplayText == "new");
            var removedOld = Assert.Single(lines, l => l.Kind == DiffLineKind.Removed && l.DisplayText == "old");

            var stagePatch = SelectedDiffPatch.Build(lines, [addedNew, removedOld], "a.txt", SelectedDiffPatchMode.MatchOld);
            Assert.NotNull(stagePatch);
            await repo.ApplyDiffPatchAsync(stagePatch!, DiffPatchAction.Stage);

            var afterStage = await repo.RefreshAsync();
            Assert.Contains(afterStage.Changes, c => c.Path == "a.txt" && c.IsStaged);
            Assert.Contains(afterStage.Changes, c => c.Path == "a.txt" && c.IsUnstaged);
            var stagedDiff = await repo.GetDiffAsync(new DiffRequest { Kind = DiffKind.Index, Path = "a.txt" });
            Assert.Contains("+new", stagedDiff);
            Assert.DoesNotContain("+skip", stagedDiff);

            var workDiff = await repo.GetDiffAsync(new DiffRequest { Kind = DiffKind.WorkTree, Path = "a.txt" });
            var unstaged = DiffLineParser.Parse(workDiff);
            var skip = Assert.Single(unstaged, l => l.Kind == DiffLineKind.Added && l.DisplayText == "skip");
            var discardPatch = SelectedDiffPatch.Build(unstaged, [skip], "a.txt", SelectedDiffPatchMode.MatchNew);
            Assert.NotNull(discardPatch);
            await repo.ApplyDiffPatchAsync(discardPatch!, DiffPatchAction.Discard);

            var text = (await File.ReadAllTextAsync(Path.Combine(root, "a.txt"))).Replace("\r\n", "\n");
            Assert.Equal("keep\nnew\nend\n", text);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task StagesSelectedLinesOfUntrackedFile()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "readme.txt"), "hello\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["readme.txt"]);
            await repo.CommitAsync("init");

            await File.WriteAllTextAsync(Path.Combine(root, "new.txt"), "one\ntwo\nthree\n");
            var lines = DiffLineParser.ParseNewFile(await File.ReadAllTextAsync(Path.Combine(root, "new.txt")));
            var two = Assert.Single(lines, l => l.Kind == DiffLineKind.Added && l.DisplayText == "two");
            var patch = SelectedDiffPatch.Build(lines, [two], "new.txt", SelectedDiffPatchMode.MatchOld, isNewFile: true);
            Assert.NotNull(patch);
            await repo.ApplyDiffPatchAsync(patch!, DiffPatchAction.Stage);

            var snap = await repo.RefreshAsync();
            Assert.Contains(snap.Changes, c => c.Path == "new.txt" && c.IsStaged);
            var stagedDiff = await repo.GetDiffAsync(new DiffRequest { Kind = DiffKind.Index, Path = "new.txt" });
            Assert.Contains("+two", stagedDiff);
            Assert.DoesNotContain("+one", stagedDiff);
            var work = (await File.ReadAllTextAsync(Path.Combine(root, "new.txt"))).Replace("\r\n", "\n");
            Assert.Equal("one\ntwo\nthree\n", work);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ResetMixedKeepsWorktreeAndClearsIndex()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "one\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("first");
            var first = (await repo.RefreshAsync()).HeadSha;

            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "two\n");
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("second");
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "three\n");
            await repo.StageAsync(["a.txt"]);

            await repo.ResetAsync(first, ResetMode.Mixed);
            var after = await repo.RefreshAsync();
            Assert.Equal(first, after.HeadSha);
            Assert.Contains(after.Changes, c => c.Path == "a.txt" && c.IsUnstaged && !c.IsStaged);
            Assert.Equal("three\n", (await File.ReadAllTextAsync(Path.Combine(root, "a.txt"))).Replace("\r\n", "\n"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ResetHardDiscardsWorktreeChanges()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "one\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("first");
            var first = (await repo.RefreshAsync()).HeadSha;

            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "two\n");
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("second");
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "three\n");

            await repo.ResetAsync(first, ResetMode.Hard);
            var after = await repo.RefreshAsync();
            Assert.Equal(first, after.HeadSha);
            Assert.DoesNotContain(after.Changes, c => c.Path == "a.txt");
            Assert.Equal("one\n", (await File.ReadAllTextAsync(Path.Combine(root, "a.txt"))).Replace("\r\n", "\n"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task MergeCommitShaCreatesMergeOnCurrentBranch()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "base.txt"), "base\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["base.txt"]);
            await repo.CommitAsync("base");

            await repo.CreateBranchAsync("side");
            await File.WriteAllTextAsync(Path.Combine(root, "side.txt"), "side\n");
            await repo.StageAsync(["side.txt"]);
            await repo.CommitAsync("add side");
            var sideSha = (await repo.RefreshAsync()).HeadSha;

            await repo.CheckoutAsync("main");
            await File.WriteAllTextAsync(Path.Combine(root, "main.txt"), "main\n");
            await repo.StageAsync(["main.txt"]);
            await repo.CommitAsync("add main");

            await repo.MergeAsync(sideSha);
            var after = await repo.RefreshAsync();
            var head = Assert.Single(after.Commits, c => c.IsHead);
            Assert.True(head.IsMerge);
            Assert.Equal("main", after.CurrentBranch);
            var message = RunCapture(root, "log", "-1", "--format=%B");
            Assert.Contains("Merge branch 'side' into main", message);
            Assert.Contains("* side:", message);
            Assert.Contains("add side", message);
            var files = await repo.GetCommitFilesAsync(head.Sha);
            Assert.Contains(files, f => f.Path == "side.txt");
            Assert.DoesNotContain(files, f => f.Path == "main.txt");
            var diff = await repo.GetDiffAsync(new DiffRequest { Kind = DiffKind.Commit, CommitSha = head.Sha, Path = "side.txt" });
            Assert.Contains("+side", diff);
            Assert.Equal("side\n", (await File.ReadAllTextAsync(Path.Combine(root, "side.txt"))).Replace("\r\n", "\n"));
            Assert.Equal("main\n", (await File.ReadAllTextAsync(Path.Combine(root, "main.txt"))).Replace("\r\n", "\n"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task CherryPickCopiesCommitOntoCurrentBranch()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "base.txt"), "base\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["base.txt"]);
            await repo.CommitAsync("base");

            await repo.CreateBranchAsync("side");
            await File.WriteAllTextAsync(Path.Combine(root, "feature.txt"), "feature\n");
            await repo.StageAsync(["feature.txt"]);
            await repo.CommitAsync("add feature");
            var featureSha = (await repo.RefreshAsync()).HeadSha;

            await repo.CheckoutAsync("main");
            var before = await repo.RefreshAsync();
            Assert.Equal("main", before.CurrentBranch);
            Assert.NotEqual(featureSha, before.HeadSha);

            await repo.CherryPickAsync(featureSha);
            var after = await repo.RefreshAsync();
            Assert.Equal("main", after.CurrentBranch);
            Assert.NotEqual(featureSha, after.HeadSha);
            Assert.Contains(after.Commits, c => c.IsHead && c.Subject == "add feature");
            Assert.Equal("feature\n", (await File.ReadAllTextAsync(Path.Combine(root, "feature.txt"))).Replace("\r\n", "\n"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task CherryPickIncludeCommitIdAppendsOrigin()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "base.txt"), "base\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["base.txt"]);
            await repo.CommitAsync("base");

            await repo.CreateBranchAsync("side");
            await File.WriteAllTextAsync(Path.Combine(root, "feature.txt"), "feature\n");
            await repo.StageAsync(["feature.txt"]);
            await repo.CommitAsync("add feature");
            var featureSha = (await repo.RefreshAsync()).HeadSha;

            await repo.CheckoutAsync("main");
            await repo.CherryPickAsync(featureSha, new CherryPickOptions { IncludeCommitId = true });

            var body = RunCapture(root, "log", "-1", "--format=%B");
            Assert.Contains("add feature", body);
            Assert.Contains($"(cherry picked from commit {featureSha})", body);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task CherryPickNoCommitStagesWithoutNewCommit()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "base.txt"), "base\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["base.txt"]);
            await repo.CommitAsync("base");

            await repo.CreateBranchAsync("side");
            await File.WriteAllTextAsync(Path.Combine(root, "feature.txt"), "feature\n");
            await repo.StageAsync(["feature.txt"]);
            await repo.CommitAsync("add feature");
            var featureSha = (await repo.RefreshAsync()).HeadSha;

            await repo.CheckoutAsync("main");
            var head = (await repo.RefreshAsync()).HeadSha;
            await repo.CherryPickAsync(featureSha, new CherryPickOptions { NoCommit = true });

            var after = await repo.RefreshAsync();
            Assert.Equal(head, after.HeadSha);
            Assert.Contains(after.Changes, c => c.Path == "feature.txt" && c.IsStaged);
            Assert.Equal("feature\n", (await File.ReadAllTextAsync(Path.Combine(root, "feature.txt"))).Replace("\r\n", "\n"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task UnbornBranchIsNotDetached()
    {
        var root = CreateTempRepo();
        try
        {
            using var repo = new GitCliRepository(root);
            var snap = await repo.RefreshAsync();
            Assert.False(snap.IsDetached);
            Assert.Equal("main", snap.CurrentBranch);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task CheckoutCommitIsDetachedThenBranchCheckoutRecovers()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "one\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("first");
            var sha = (await repo.RefreshAsync()).HeadSha;

            await repo.CheckoutAsync(sha);
            var detached = await repo.RefreshAsync();
            Assert.True(detached.IsDetached);
            Assert.StartsWith("detached ", detached.CurrentBranch);
            var headCommit = Assert.Single(detached.Commits, c => c.IsHead);
            Assert.Contains("HEAD", headCommit.Decorations);

            await repo.CheckoutAsync("main");
            var attached = await repo.RefreshAsync();
            Assert.False(attached.IsDetached);
            Assert.Equal("main", attached.CurrentBranch);
            var current = Assert.Single(attached.Commits, c => c.IsHead);
            Assert.Contains("main", current.Decorations);
            Assert.DoesNotContain("HEAD", current.Decorations);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task DetachedCommitAppearsInLibGit2History()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "one\n");
            using var repo = new GitCliRepository(root, new LibGit2HistoryReader());
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("first");
            var baseSha = (await repo.RefreshAsync()).HeadSha;

            await repo.CheckoutAsync(baseSha);
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "two\n");
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("detached commit");

            var snap = await repo.RefreshAsync();
            Assert.True(snap.IsDetached);
            var head = Assert.Single(snap.Commits, c => c.Subject == "detached commit");
            Assert.True(head.IsHead);
            Assert.Contains("HEAD", head.Decorations);
            Assert.Contains(baseSha, head.ParentShas);
            Assert.Contains(snap.Commits, c => c.Subject == "first" && c.Decorations.Contains("main"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task LibGit2HistoryDoesNotMarkAttachedHeadAsDetached()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "one\n");
            using var repo = new GitCliRepository(root, new LibGit2HistoryReader());
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("first");

            var snap = await repo.RefreshAsync();
            Assert.False(snap.IsDetached);
            Assert.Equal("main", snap.CurrentBranch);
            var current = Assert.Single(snap.Commits, c => c.IsHead);
            Assert.Contains("main", current.Decorations);
            Assert.DoesNotContain("HEAD", current.Decorations);
            Assert.DoesNotContain(current.Decorations, d => d.StartsWith("HEAD ->", StringComparison.Ordinal));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task CheckoutRemoteTrackingRefCreatesLocalBranch()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "one\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("first");
            var first = (await repo.RefreshAsync()).HeadSha;
            Run(root, "branch", "other");
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "two\n");
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("second");
            Run(root, "update-ref", "refs/remotes/origin/feature", first);

            var snap = await repo.RefreshAsync();
            var choices = CheckoutTargets.ForCommit(first, snap.Branches);
            var remote = Assert.Single(choices, c => c.IsRemote);
            Assert.Equal("origin/feature", remote.RefOrSha);
            Assert.Equal("feature", remote.LocalName);

            await repo.CreateBranchAsync(remote.LocalName, remote.RefOrSha);
            var after = await repo.RefreshAsync();
            Assert.False(after.IsDetached);
            Assert.Equal("feature", after.CurrentBranch);
            Assert.Equal(first, after.HeadSha);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task CheckoutOrResetBranchMovesExistingLocalOntoRemoteTip()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "one\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("first");
            var first = (await repo.RefreshAsync()).HeadSha;
            Run(root, "branch", "feature");
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "two\n");
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("second");
            var second = (await repo.RefreshAsync()).HeadSha;
            Run(root, "update-ref", "refs/remotes/origin/feature", second);
            await repo.CheckoutAsync("feature");

            var before = await repo.RefreshAsync();
            Assert.Equal("feature", before.CurrentBranch);
            Assert.Equal(first, before.HeadSha);

            await repo.CheckoutOrResetBranchAsync("feature", "origin/feature");
            var after = await repo.RefreshAsync();
            Assert.False(after.IsDetached);
            Assert.Equal("feature", after.CurrentBranch);
            Assert.Equal(second, after.HeadSha);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task CloneCopiesRemoteIntoDestination()
    {
        var source = CreateTempRepo();
        var destRoot = Path.Combine(Path.GetTempPath(), "gittree-tests", Guid.NewGuid().ToString("N"));
        var dest = Path.Combine(destRoot, "copy");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(source, "note.txt"), "cloned\n");
            using (var repo = new GitCliRepository(source))
            {
                await repo.StageAsync(["note.txt"]);
                await repo.CommitAsync("seed");
            }

            await GitCloner.CloneAsync(source, dest);
            Assert.True(File.Exists(Path.Combine(dest, "note.txt")));
            Assert.Equal("cloned", (await File.ReadAllTextAsync(Path.Combine(dest, "note.txt"))).Trim());
        }
        finally
        {
            TryDelete(source);
            TryDelete(destRoot);
        }
    }

    [Fact]
    public async Task RenameKeepsThePushTargetAndPushUsesIt()
    {
        var bare = CreateBareRepo();
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "one\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("first");
            Run(root, "remote", "add", "origin", bare);

            await repo.SetUpstreamAsync("main", "origin", "published");
            var targeted = await repo.RefreshAsync();
            var main = targeted.Branches.Single(b => !b.IsRemote && b.Name == "main");
            Assert.Equal("origin/published", main.Upstream);
            Assert.Equal("origin/published", main.PushTargetLabel);

            await repo.RenameBranchAsync("main", "local-main");
            var renamed = await repo.RefreshAsync();
            Assert.Equal("local-main", renamed.CurrentBranch);
            var moved = renamed.Branches.Single(b => !b.IsRemote && b.Name == "local-main");
            Assert.Equal("origin/published", moved.Upstream);
            Assert.True(moved.IsCurrent);
            Assert.DoesNotContain(renamed.Branches, b => !b.IsRemote && b.Name == "main");

            await repo.PushAsync();
            Assert.True(RefExists(bare, "refs/heads/published"));
            Assert.False(RefExists(bare, "refs/heads/local-main"));
            Assert.Equal(renamed.HeadSha, RunCapture(bare, "rev-parse", "refs/heads/published").Trim());

            await repo.UnsetUpstreamAsync("local-main");
            var cleared = await repo.RefreshAsync();
            Assert.Null(cleared.Branches.Single(b => b.Name == "local-main" && !b.IsRemote).Upstream);

            await repo.PushAsync();
            Assert.True(RefExists(bare, "refs/heads/local-main"));
        }
        finally
        {
            TryDelete(root);
            TryDelete(bare);
        }
    }

    [Fact]
    public async Task RenameAndUpstreamWorkForANestedBranchThatIsNotCheckedOut()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "one\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("first");
            Run(root, "remote", "add", "origin", "https://example.com/repo.git");
            await repo.CreateBranchAsync("feature/foo");
            await repo.CheckoutAsync("main");

            await repo.RenameBranchAsync("feature/foo", "feature/bar");
            await repo.SetUpstreamAsync("feature/bar", "origin", "teams/review");
            var snap = await repo.RefreshAsync();

            Assert.Equal("main", snap.CurrentBranch);
            Assert.DoesNotContain(snap.Branches, b => !b.IsRemote && b.Name == "feature/foo");
            var nested = snap.Branches.Single(b => !b.IsRemote && b.Name == "feature/bar");
            Assert.Equal("origin/teams/review", nested.Upstream);
            Assert.Equal("origin/teams/review", nested.PushTargetLabel);
            await Assert.ThrowsAsync<ArgumentException>(() => repo.RenameBranchAsync("feature/bar", "bad name"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task AmendReplacesLastCommitAndKeepsItsMessageReadable()
    {
        var root = CreateTempRepo();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "one\n");
            using var repo = new GitCliRepository(root);
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("first line\n\nbody text");
            var before = await repo.RefreshAsync();

            Assert.Equal("first line\n\nbody text", await repo.GetCommitMessageAsync("HEAD"));

            await File.WriteAllTextAsync(Path.Combine(root, "b.txt"), "two\n");
            await repo.StageAsync(["b.txt"]);
            await repo.CommitAsync("reworded", amend: true);
            var after = await repo.RefreshAsync();

            Assert.NotEqual(before.HeadSha, after.HeadSha);
            Assert.Single(after.Commits);
            Assert.Equal("reworded", after.Commits[0].Subject);
            Assert.Contains("b.txt", RunCapture(root, "show", "--name-only", "--format=", "HEAD"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoryLimitCapsLoadedCommits(bool useLibGit2)
    {
        var root = CreateTempRepo();
        try
        {
            for (var i = 0; i < 5; i++)
                Run(root, "commit", "--allow-empty", "-m", $"c{i}");

            using var repo = new GitCliRepository(root, useLibGit2 ? new LibGit2HistoryReader() : null)
            {
                HistoryLimit = 3
            };
            Assert.Equal(3, (await repo.RefreshAsync()).Commits.Count);

            repo.HistoryLimit = 6;
            Assert.Equal(5, (await repo.RefreshAsync()).Commits.Count);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task TagsCanBeCreatedPushedAndDeleted()
    {
        var bare = CreateBareRepo();
        var root = CreateTempRepo();
        try
        {
            using var repo = new GitCliRepository(root);
            Run(root, "commit", "--allow-empty", "-m", "first");
            var first = (await repo.RefreshAsync()).HeadSha;
            Run(root, "commit", "--allow-empty", "-m", "second");
            Run(root, "remote", "add", "origin", bare);

            await repo.CreateTagAsync("v1", first);
            await repo.CreateTagAsync("v2", "HEAD", "Release 2");
            var snapshot = await repo.RefreshAsync();
            Assert.Contains(snapshot.Tags, t => t.Name == "v1");
            Assert.Contains(snapshot.Tags, t => t.Name == "v2");
            Assert.Equal(first, RunCapture(root, "rev-parse", "v1^{commit}").Trim());
            Assert.Equal("commit", RunCapture(root, "cat-file", "-t", "v1").Trim());
            Assert.Equal("tag", RunCapture(root, "cat-file", "-t", "v2").Trim());

            await repo.PushTagAsync("origin", "v2");
            Assert.True(RefExists(bare, "refs/tags/v2"));
            Assert.False(RefExists(bare, "refs/tags/v1"));

            await repo.DeleteRemoteTagAsync("origin", "v2");
            Assert.False(RefExists(bare, "refs/tags/v2"));

            await repo.DeleteTagAsync("v1");
            Assert.DoesNotContain((await repo.RefreshAsync()).Tags, t => t.Name == "v1");
        }
        finally
        {
            TryDelete(root);
            TryDelete(bare);
        }
    }

    [Fact]
    public async Task ForcePushWithLeaseReplacesRewrittenRemoteBranch()
    {
        var bare = CreateBareRepo();
        var root = CreateTempRepo();
        try
        {
            using var repo = new GitCliRepository(root);
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "one\n");
            await repo.StageAsync(["a.txt"]);
            await repo.CommitAsync("first");
            Run(root, "remote", "add", "origin", bare);
            Run(root, "push", "-u", "origin", "main");

            await repo.CommitAsync("first rewritten", amend: true);
            await Assert.ThrowsAnyAsync<Exception>(() => repo.PushAsync());

            await repo.PushAsync(forceWithLease: true);
            var head = RunCapture(root, "rev-parse", "HEAD").Trim();
            Assert.Equal(head, RunCapture(bare, "rev-parse", "refs/heads/main").Trim());
        }
        finally
        {
            TryDelete(root);
            TryDelete(bare);
        }
    }

    private static string CreateTempRepo()
    {
        var root = Path.Combine(Path.GetTempPath(), "gittree-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Run(root, "init", "-b", "main");
        Run(root, "config", "user.email", "test@gittree.local");
        Run(root, "config", "user.name", "GitTree Tests");
        Run(root, "config", "core.autocrlf", "false");
        return root;
    }

    private static string CreateBareRepo()
    {
        var root = Path.Combine(Path.GetTempPath(), "gittree-tests", Guid.NewGuid().ToString("N") + ".git");
        Directory.CreateDirectory(root);
        Run(root, "init", "--bare");
        return root;
    }

    private static bool RefExists(string dir, string gitRef)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        psi.ArgumentList.Add("show-ref");
        psi.ArgumentList.Add("--verify");
        psi.ArgumentList.Add("--quiet");
        psi.ArgumentList.Add(gitRef);
        using var proc = System.Diagnostics.Process.Start(psi)!;
        proc.WaitForExit();
        return proc.ExitCode == 0;
    }

    private static void Run(string dir, params string[] args) =>
        RunCapture(dir, args);

    private static string RunCapture(string dir, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        using var proc = System.Diagnostics.Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException(stderr);
        return stdout;
    }

    private static void TryDelete(string root)
    {
        try
        {
            foreach (var info in new DirectoryInfo(root).GetFileSystemInfos("*", SearchOption.AllDirectories))
                info.Attributes = FileAttributes.Normal;
            Directory.Delete(root, true);
        }
        catch
        {
            // temp cleanup is best-effort on Windows
        }
    }
}
