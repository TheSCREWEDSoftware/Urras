using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Urras.Core.Accounts;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// Undoing the last commit, resetting to a commit, renaming branches, ignoring files and managing remotes
public partial class MainWindow
{
    // The commit just made, so the strip under Commit can offer to take it back while it's still the newest
    private sealed record MadeCommit(string Repository, string Hash, string Summary, string Description,
                                     IReadOnlyList<CoAuthor> CoAuthors);

    private MadeCommit? _madeCommit;

    private void InitializeManageTools()
    {
        UndoCommitButton.Click += async (_, _) => await UndoLastCommitAsync();
        CommitChecksPanel.PointerPressed += (_, e) =>
        {
            if (_checksUrl != null && e.GetCurrentPoint(CommitChecksPanel).Properties.IsLeftButtonPressed)
                _ = Report(SystemShell.OpenUrl(_checksUrl));
        };
    }

    // Called after a commit succeeds
    private async Task RememberCommitAsync(string summary, string description, IReadOnlyList<CoAuthor> coAuthors)
    {
        if (_repository == null || await _repository.GetHeadAsync() is not { } head)
            return;
        _madeCommit = new MadeCommit(_repository.Path, head, summary, description, coAuthors.ToList());
        UpdateUndoBar();
    }

    // The strip shows while the commit just made is still the one the branch is on
    private void UpdateUndoBar()
    {
        bool show = _madeCommit is { } made && _repository?.Path == made.Repository &&
                    _status?.HeadCommit == made.Hash;
        UndoCommitBar.IsVisible = show;
        if (show)
            UndoCommitText.Text = Tr.T("MANAGE.COMMITTED", ("summary", _madeCommit!.Summary));
    }

    private async Task UndoLastCommitAsync()
    {
        if (_repository == null || _madeCommit is not { } made)
            return;

        // A pushed commit is on the remote too; taking it back here means the next push has to force
        bool pushed = _status?.Upstream != null && !(await _repository.GetUnpushedAsync(1)).Contains(made.Hash);
        if (pushed && !await Dialogs.ConfirmAsync(this, Tr.T("MANAGE.UNDO_COMMIT"),
                                                  Tr.T("MANAGE.ALREADY_PUSHED"),
                                                  Tr.T("MANAGE.UNDO_ANYWAY")))
            return;

        if (!await RunGitAsync(Tr.T("MANAGE.UNDOING_COMMIT"), repository => repository.UndoLastCommitAsync(),
                               Tr.T("MANAGE.TOOK_BACK", ("summary", made.Summary))))
            return;

        _madeCommit = null;
        UpdateUndoBar();
        // The message comes back for committing again, unless something new has been written meanwhile
        if (string.IsNullOrWhiteSpace(SummaryBox.Text) && string.IsNullOrWhiteSpace(DescriptionBox.Text))
        {
            SummaryBox.Text = made.Summary;
            DescriptionBox.Text = made.Description;
            SetCoAuthors(made.CoAuthors);
        }
    }

    // Moves the current branch to a commit, keeping the changes staged or unstaged, or throwing them away
    private async Task ResetToCommitAsync(CommitInfo commit)
    {
        if (_repository == null || _status == null)
            return;

        string branch = _status.Branch ?? "HEAD";
        string pushedNote = _status.Upstream != null
            ? Tr.T("MANAGE.PUSHED_NOTE")
            : string.Empty;
        int choice = await Dialogs.PickActionAsync(this, Tr.T("MANAGE.RESET_TO", ("commit", commit.ShortHash)),
                                                   Tr.T("MANAGE.MOVE_BACK", ("branch", branch),
                                                        ("commit", commit.ShortHash), ("subject", commit.Subject)) +
                                                   pushedNote, null,
                                                   Tr.T("MANAGE.KEEP_STAGED"), Tr.T("MANAGE.KEEP_UNSTAGED"),
                                                   Tr.T("MANAGE.THROW_AWAY_ASK"));
        ResetMode? mode = choice switch
        {
            0 => ResetMode.Soft,
            1 => ResetMode.Mixed,
            2 => ResetMode.Hard,
            _ => null
        };
        if (mode == null)
            return;

        string? backup = null;
        if (mode == ResetMode.Hard)
        {
            if (!await Dialogs.ConfirmAsync(this, Tr.T("MANAGE.THROW_CHANGES_AWAY"),
                                            Tr.T("MANAGE.THROW_AWAY_TEXT", ("commit", commit.ShortHash),
                                                 ("branch", branch)), Tr.T("MANAGE.THROW_AWAY")))
                return;
            backup = GitRepository.BackupTagName(_status.Branch, DateTime.Now);
            GitResult tagged = await _repository.CreateTagAsync(backup, "HEAD", null);
            if (!ReportResult(tagged, null))
                return;
        }

        await RunGitAsync(Tr.T("MANAGE.RESETTING", ("commit", commit.ShortHash)),
                          repository => repository.ResetAsync(commit.Hash, mode.Value),
                          Tr.T("MANAGE.IS_AT_NOW", ("branch", branch), ("commit", commit.ShortHash)) +
                          (backup == null ? string.Empty : " " + Tr.T("MANAGE.OLD_COMMITS_KEPT", ("tag", backup))));
    }

    // given: a branch picked already, from the branch box's menus; otherwise asked for
    private async Task RenameBranchAsync(string? given = null)
    {
        if (_repository == null)
            return;

        List<BranchInfo> locals = _branches.Where(branch => !branch.IsRemote).ToList();
        string? current = locals.FirstOrDefault(branch => branch.IsCurrent)?.Name;
        string? name = given ?? (locals.Count == 1 ? locals[0].Name
            : await Dialogs.ChooseAsync(this, Tr.T("MANAGE.RENAME_BRANCH"), Tr.T("MANAGE.BRANCH_TO_RENAME"),
                                        locals.Select(branch => branch.Name).OrderBy(item => item != current)));
        if (name == null || locals.FirstOrDefault(branch => branch.Name == name) is not { } chosen)
            return;

        string? newName = await Dialogs.PromptAsync(this, Tr.T("MANAGE.RENAME_BRANCH"),
                                                    Tr.T("REMOTES.NEW_NAME", ("remote", name)), name);
        if (newName == null || newName == name)
            return;

        bool remote = chosen.Upstream != null &&
                      await Dialogs.ConfirmAsync(this, Tr.T("MANAGE.RENAME_ON_REMOTE"),
                                                 Tr.T("MANAGE.ALSO_ON", ("name", name), ("remote", chosen.Upstream)),
                                                 Tr.T("MANAGE.RENAME_THERE"));
        await RunGitAsync(Tr.T("MANAGE.RENAMING", ("name", name)),
                          repository => repository.RenameBranchAsync(name, newName, remote),
                          Tr.T("MANAGE.RENAMED", ("name", name), ("newName", newName)));
    }

    // Ignore this file, every file of its kind, or its folder, for a file Git isn't tracking yet
    private void AddIgnoreItems(ContextMenu menu, FileChange change)
    {
        if (change.Kind != ChangeKind.Untracked)
            return;

        (string file, string? extension, string? folder) = GitRepository.IgnorePatterns(change.Path);
        MenuItem ignore = new MenuItem { Header = Tr.T("MANAGE.IGNORE") };
        ignore.Items.Add(IgnoreItem(Tr.T("MANAGE.FILE"), file));
        if (extension != null)
            ignore.Items.Add(IgnoreItem(Tr.T("MANAGE.ALL_FILES", ("extension", extension[1..])), extension));
        if (folder != null)
            ignore.Items.Add(IgnoreItem(Tr.T("MANAGE.ITS_FOLDER", ("folder", folder.Trim('/'))), folder));
        menu.Items.Add(ignore);
        menu.Items.Add(new Separator());
    }

    private MenuItem IgnoreItem(string header, string pattern)
    {
        MenuItem item = new MenuItem { Header = header };
        ToolTip.SetTip(item, Tr.T("MANAGE.ADDS_PATTERN", ("pattern", pattern)));
        item.Click += async (_, _) =>
        {
            if (_repository == null)
                return;
            if (ReportResult(await _repository.AddToGitIgnoreAsync(pattern),
                             Tr.T("MANAGE.ADDED_PATTERN", ("pattern", pattern))))
                await RefreshAsync();
        };
        return item;
    }

    // Checks found per commit; finished ones are kept, running ones are asked again after a while
    private readonly Dictionary<string, (DateTime Asked, CommitChecks? Checks)> _checks = new();
    private static readonly TimeSpan RunningChecksAge = TimeSpan.FromSeconds(30);
    private string? _checksUrl;

    // The commit's CI result from the platform its origin is on, when you're signed in there
    private async Task ShowChecksAsync(CommitInfo commit)
    {
        CommitChecksPanel.IsVisible = false;
        if (_accounts == null || _repository == null || RemoteForChecks(_repository.Path) is not { } remote)
            return;

        CommitChecks? checks;
        bool known = _checks.TryGetValue(commit.Hash, out (DateTime Asked, CommitChecks? Checks) cached) &&
                     (cached.Checks?.State != CheckState.Running || DateTime.UtcNow - cached.Asked < RunningChecksAge);
        if (known)
            checks = cached.Checks;
        else
        {
            try
            {
                PlatformClient? client = await _accounts.ClientForHostAsync(remote.Host);
                if (client == null)
                    return;
                checks = await PlatformClient.SafelyAsync(() => client.GetChecksAsync(remote.Owner, remote.Name,
                                                                                      commit.Hash));
                _checks[commit.Hash] = (DateTime.UtcNow, checks);
            }
            catch (PlatformException)
            {
                // Offline, or a token without access to CI: the details simply don't mention checks
                return;
            }
        }

        if (checks == null || !ReferenceEquals(CommitDetails.DataContext, commit))
            return;
        CommitChecksDot.Fill = ThemeBrushes.Get(checks.State switch
        {
            CheckState.Passed => ThemeColours.ADDED,
            CheckState.Failed => ThemeColours.ERROR,
            CheckState.Running => ThemeColours.ATTENTION,
            _ => ThemeColours.MUTED_TEXT
        });
        CommitChecksText.Text = checks.Summary;
        ToolTip.SetTip(CommitChecksPanel, Tr.T("MANAGE.OPEN_CHECKS_WEBSITE"));
        _checksUrl = checks.WebUrl;
        CommitChecksPanel.IsVisible = true;
    }

    // The commits live on origin; a repository without one uses its first remote
    private static RemoteIdentity? RemoteForChecks(string path)
    {
        Dictionary<string, RemoteIdentity> remotes = RemoteIdentity.ReadAll(path);
        return remotes.TryGetValue(RemoteIdentity.ORIGIN, out RemoteIdentity? origin) ? origin
             : remotes.Values.FirstOrDefault();
    }

    // Stash these files, or save their changes as a patch, from the Changes right-click menu
    private void AddSelectionItems(ContextMenu menu, ListBox list)
    {
        List<FileChange> chosen = Selected(list);
        if (chosen.Count == 0)
            return;

        string these = Tr.Count("MANAGE.THESE_FILES", chosen.Count);
        AddMenuItem(menu, Tr.T("MANAGE.STASH_THESE", ("files", these)), () => StashFilesAsync(chosen));
        // A patch can't hold a file Git doesn't know about yet
        if (chosen.Any(change => change.Kind != ChangeKind.Untracked))
            AddMenuItem(menu, Tr.T("MANAGE.SAVE_AS_PATCH", ("files", these)),
                        () => SaveChangesPatchAsync(chosen, list == StagedList));
        menu.Items.Add(new Separator());
    }

    private async Task StashFilesAsync(List<FileChange> files)
    {
        string? message = await Dialogs.PromptAsync(this, Tr.T("MANAGE.STASH_FILES"),
                                                    Tr.T("MANAGE.STASH_NAME"), optional: true);
        // Cancel leaves the files alone; OK with no name stashes them without one
        if (message == null)
            return;
        List<string> paths = files.Select(change => change.Path).ToList();
        await RunGitAsync(Tr.T("STATUS.STASHING"), repository => repository.StashFilesAsync(paths, message),
                          Tr.T("MANAGE.STASHED", ("what", paths.Count == 1 ? paths[0]
                                                                          : Tr.Count("STATUS.FILES", paths.Count))));
    }

    private async Task SaveChangesPatchAsync(List<FileChange> files, bool staged)
    {
        if (await PickSaveFileAsync(Tr.T("MANAGE.SAVE_CHANGES_PATCH"), "changes.patch") is not { } file)
            return;
        List<string> paths = files.Where(change => change.Kind != ChangeKind.Untracked)
                                  .Select(change => change.Path).ToList();
        await RunGitAsync(Tr.T("MANAGE.SAVING_PATCH"),
                          repository => repository.SaveChangesPatchAsync(paths, staged, file),
                          Tr.T("MANAGE.SAVED", ("file", file)));
    }

    private async Task SaveCommitPatchAsync(CommitInfo commit)
    {
        if (await PickSaveFileAsync(Tr.T("MANAGE.SAVE_COMMIT_PATCH"), commit.ShortHash + ".patch") is not { } file)
            return;
        await RunGitAsync(Tr.T("MANAGE.SAVING_PATCH"), repository => repository.SaveCommitPatchAsync(commit.Hash, file),
                          Tr.T("MANAGE.SAVED", ("file", file)));
    }

    private async Task ExportZipAsync(CommitInfo commit)
    {
        string name = (_repository == null ? "files" : Path.GetFileName(_repository.Path)) + "-" + commit.ShortHash;
        if (await PickSaveFileAsync(Tr.T("MANAGE.EXPORT_FILES_ZIP"), name + ".zip") is not { } file)
            return;
        await RunGitAsync(Tr.T("MANAGE.EXPORTING"), repository => repository.ExportZipAsync(commit.Hash, file),
                          Tr.T("MANAGE.SAVED_FILES_AT", ("commit", commit.ShortHash), ("file", file)));
    }

    // A patch from git format-patch can become commits again; any patch can be applied as changes
    private async Task ApplyPatchAsync()
    {
        IReadOnlyList<IStorageFile> picked = await StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions { Title = Tr.T("MANAGE.APPLY_PATCH"), AllowMultiple = false });
        if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } file)
            return;

        bool asCommits = false;
        if (GitRepository.IsMailPatch(file))
        {
            int choice = await Dialogs.PickActionAsync(this, Tr.T("MANAGE.APPLY_PATCH"),
                                                       Tr.T("MANAGE.PATCH_HOLDS", ("file", Path.GetFileName(file))),
                                                       null,
                                                       Tr.T("MANAGE.MAKE_COMMITS"), Tr.T("MANAGE.ONLY_CHANGES"));
            if (choice < 0)
                return;
            asCommits = choice == 0;
        }

        await RunGitAsync(Tr.T("MANAGE.APPLYING_PATCH"), repository => repository.ApplyPatchAsync(file, asCommits),
                          asCommits ? Tr.T("MANAGE.APPLIED_COMMITS") : Tr.T("MANAGE.APPLIED_CHANGES_THEY_RE"));
    }

    // Branches merged into the main branch, or gone from the remote, ticked and deleted together
    private async Task CleanUpBranchesAsync()
    {
        if (_repository == null)
            return;

        List<BranchCleanup> candidates = await _repository.GetCleanupCandidatesAsync();
        if (candidates.Count == 0)
        {
            SetStatus(Tr.T("MANAGE.NO_BRANCHES_CLEAN_UP"),
                      false);
            return;
        }

        // A branch only gone from the remote may hold commits merged nowhere, so it starts unticked
        List<BranchCleanup>? chosen = await Dialogs.ChooseManyAsync(this, Tr.T("MANAGE.CLEAN_UP"),
                                                                    Tr.T("MANAGE.CLEAN_UP_TEXT"),
                                                                    candidates, Tr.T("ACTION.DELETE"),
                                                                    branch => branch.Merged);
        if (chosen == null || chosen.Count == 0)
            return;

        List<BranchCleanup> unmerged = chosen.Where(branch => !branch.Merged).ToList();
        if (unmerged.Count > 0 &&
            !await Dialogs.ConfirmAsync(this, Tr.T("MANAGE.NOT_MERGED"),
                                        Tr.Count("MANAGE.NOT_MERGED_TEXT", unmerged.Count,
                                                 ("names", Words.List(unmerged.Select(branch => branch.Name)))),
                                        Tr.T("STATUS.DELETE_ANYWAY")))
            return;

        List<string> failed = new List<string>();
        foreach (BranchCleanup branch in chosen)
        {
            // Merged was checked against the remote's main branch, which branch -d ignores; unmerged were confirmed
            if (!(await _repository.DeleteBranchAsync(branch.Name, true)).Success)
                failed.Add(branch.Name);
        }

        SetStatus(failed.Count == 0 ? Tr.Count("MANAGE.DELETED_BRANCHES", chosen.Count)
                                    : Tr.T("MANAGE.COULDNT_DELETE", ("names", string.Join(", ", failed))),
                                    failed.Count > 0);
        await RefreshAsync();
    }

    private async Task<string?> PickSaveFileAsync(string title, string suggestedName)
    {
        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions { Title = title, SuggestedFileName = suggestedName });
        return file?.TryGetLocalPath();
    }

    private async Task ManageRemotesAsync()
    {
        if (_repository != null)
            await Dialogs.RemotesAsync(this, _repository);
        await RefreshAsync();
    }
}
