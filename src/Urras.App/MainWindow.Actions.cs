using Avalonia.Controls;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// Branch and stash menus, commit actions, merge and rebase with conflict handling, and repository settings
public partial class MainWindow
{
    private const int MAX_FILES_LISTED = 15;

    private OperationState _operation = OperationState.None;

    private void InitializeActions()
    {
        BranchMenuButton.Click += (_, _) => ShowBranchMenu();
        StashMenuButton.Click += (_, _) => ShowStashMenu();
        ContinueButton.Click += async (_, _) => await ContinueOperationAsync();
        AbortButton.Click += async (_, _) => await AbortOperationAsync();
    }

    // Menus

    private void ShowBranchMenu()
    {
        ContextMenu menu = new ContextMenu();
        AddMenuItem(menu, Tr.T("ACTIONS.ALL_BRANCHES_EVERY_REMOTE"), ChooseAnyBranchAsync);
        AddMenuItem(menu, Tr.T("ACTIONS.NEW_BRANCH"), CreateBranchAsync);
        AddMenuItem(menu, Tr.T("ACTIONS.RENAME_BRANCH"), () => RenameBranchAsync());
        AddMenuItem(menu, Tr.T("ACTIONS.DELETE_BRANCH"), () => DeleteBranchAsync());
        AddMenuItem(menu, Tr.T("ACTIONS.CLEAN_UP_BRANCHES"), CleanUpBranchesAsync);
        menu.Items.Add(new Separator());
        AddMenuItem(menu, Tr.T("ACTIONS.MERGE_BRANCH_CURRENT_ONE"), () => MergeBranchAsync());
        AddMenuItem(menu, Tr.T("ACTIONS.REBASE_CURRENT_BRANCH_ONTO"), RebaseBranchAsync);
        AddMenuItem(menu, Tr.T("ACTIONS.COMPARE_BRANCH"), CompareWithBranchAsync);
        AddMenuItem(menu, Tr.T("ACTIONS.CREATE_PULL_REQUEST_CTRL"), OpenNewPullRequestAsync);
        AddMenuItem(menu, Tr.T("ACTIONS.PULL_REQUESTS"), ShowPullRequestsAsync);
        menu.Items.Add(new Separator());
        AddMenuItem(menu, Tr.T("ACTIONS.TAGS"), ManageTagsAsync);
        AddMenuItem(menu, Tr.T("ACTIONS.REMOTES"), ManageRemotesAsync);
        AddMenuItem(menu, Tr.T("ACTIONS.APPLY_PATCH"), ApplyPatchAsync);
        AddMenuItem(menu, Tr.T("ACTIONS.REFLOG_FIND_LOST_COMMITS"), ShowReflogAsync);
        AddMenuItem(menu, Tr.T("ACTIONS.SUBMODULES"), ManageSubmodulesAsync);
        AddMenuItem(menu, Tr.T("ACTIONS.WORKTREES"), ManageWorktreesAsync);
        AddMenuItem(menu, Tr.T("ACTIONS.GIT_LFS"), ManageLfsAsync);
        AddMenuItem(menu, Tr.T("ACTIONS.STATISTICS"), ShowStatisticsAsync);
        AddMenuItem(menu, Tr.T("ACTIONS.COMMANDS"), ManageCommandsAsync);
        foreach (Urras.Core.Commands.CustomCommand command in _settings.CustomCommands
                     .Where(command => command.Scope == Urras.Core.Commands.CommandScope.Repository))
            AddMenuItem(menu, "▸ " + command.Name, () => RunCustomCommandAsync(command, CurrentContext()));
        AddMenuItem(menu, Tr.T("ACTIONS.REPOSITORY_SETTINGS"), () => RepositorySettingsAsync(_repository?.Path));
        menu.Open(BranchMenuButton);
    }

    // Every branch of every remote, searchable, for the ones the branch box leaves out
    private async Task ChooseAnyBranchAsync()
    {
        List<BranchInfo> others = _branches.Where(branch => !branch.IsCurrent).ToList();
        string? name = await Dialogs.ChooseAsync(this, Tr.T("ACTIONS.ALL_BRANCHES"), Tr.T("ACTIONS.TYPE_TO_FILTER"),
                                                 others.Select(branch => branch.Name));
        if (others.FirstOrDefault(branch => branch.Name == name) is { } chosen)
            await SwitchFromQuickLaunchAsync(chosen);
    }

    private void ShowStashMenu()
    {
        ContextMenu menu = new ContextMenu();
        AddMenuItem(menu, Tr.T("ACTIONS.STASH_CHANGES"), StashChangesAsync);
        AddMenuItem(menu, Tr.T("ACTIONS.STASHES"), ManageStashesAsync);
        menu.Open(StashMenuButton);
    }

    // Adds commit actions to the history menu
    private void AddCommitActions(ContextMenu menu, CommitInfo commit)
    {
        menu.Items.Add(new Separator());
        AddMenuItem(menu, Tr.T("ACTIONS.CREATE_TAG_HERE"), () => CreateTagAsync(commit));
        AddMenuItem(menu, Tr.T("ACTIONS.CHECK_OUT_COMMIT_ASK"), () => CheckoutCommitAsync(commit));
        AddMenuItem(menu, Tr.T("ACTIONS.REVERT_COMMIT_ASK"), () => RevertCommitAsync(commit));
        AddMenuItem(menu, Tr.T("ACTIONS.RESET_TO_COMMIT"), () => ResetToCommitAsync(commit));
        AddMenuItem(menu, Tr.T("ACTIONS.SAVE_PATCH"), () => SaveCommitPatchAsync(commit));
        AddMenuItem(menu, Tr.T("ACTIONS.EXPORT_ZIP"), () => ExportZipAsync(commit));
        AddMenuItem(menu, Tr.T("ACTIONS.CHERRY_PICK_ASK"), () => CherryPickAsync(commit));
        AddMenuItem(menu, Tr.T("ACTIONS.INTERACTIVE_REBASE"), () => InteractiveRebaseAsync(commit));
    }

    private async Task ShowStatisticsAsync()
    {
        if (_repository != null)
            await new StatisticsWindow(_repository, Path.GetFileName(_repository.Path)).ShowDialog(this);
    }

    // Rewrites the current branch's commits after onto: reorder, reword, squash, fix up, edit or drop them
    private async Task InteractiveRebaseAsync(CommitInfo onto)
    {
        if (_repository == null || _status == null)
            return;

        if (_status.Staged.Count > 0 || _status.Unstaged.Any(change => change.Kind != ChangeKind.Untracked))
        {
            SetStatus(Tr.T("ACTIONS.COMMIT_STASH_YOUR_CHANGES"), true);
            return;
        }

        List<CommitInfo> commits = await _repository.GetRebaseCommitsAsync(onto.Hash);
        if (commits.Count == 0)
        {
            SetStatus(Tr.T("ACTIONS.NO_COMMITS_AFTER", ("commit", onto.ShortHash)), false);
            return;
        }

        bool hasMerges = await _repository.HasMergesSinceAsync(onto.Hash);
        InteractiveRebaseWindow window = new InteractiveRebaseWindow(_status.Branch ?? "HEAD", onto, commits,
                                                                     hasMerges);
        if (!await window.ShowDialog<bool>(this))
            return;

        string? tag = window.CreateBackup ? GitRepository.BackupTagName(_status.Branch, DateTime.Now) : null;
        string done = Tr.T("ACTIONS.REBASE_FINISHED") +
                      (tag == null ? string.Empty : " " + Tr.T("MANAGE.OLD_COMMITS_KEPT", ("tag", tag)));
        await RunGitAsync(Tr.T("ACTIONS.REBASING"),
                          repository => repository.InteractiveRebaseAsync(onto.Hash, window.Plan, tag),
                          done);
    }

    // Commit actions

    private async Task CreateTagAsync(CommitInfo commit)
    {
        string? name = await Dialogs.PromptAsync(this, Tr.T("ACTIONS.CREATE_TAG"),
                                                 Tr.T("ACTIONS.TAG_NAME_FOR", ("commit", commit.ShortHash)));
        if (name == null)
            return;

        string? message = await Dialogs.PromptAsync(this, Tr.T("ACTIONS.CREATE_TAG"),
                                                    Tr.T("ACTIONS.TAG_MESSAGE"));
        await RunGitAsync(Tr.T("ACTIONS.CREATING_TAG", ("name", name)),
                          repository => repository.CreateTagAsync(name, commit.Hash, message),
                          Tr.T("ACTIONS.CREATED_TAG", ("name", name)));
    }

    private async Task CheckoutCommitAsync(CommitInfo commit)
    {
        bool confirm = await ConfirmIfAsync(_settings.Prompts.CheckingOutCommits, Tr.T("ACTIONS.CHECK_OUT_COMMIT"),
                                            Tr.T("ACTIONS.CHECK_OUT_QUESTION", ("commit", commit.ShortHash),
                                                 ("subject", commit.Subject)),
                                            Tr.T("ACTION.CHECK_OUT"));
        if (confirm)
            await RunGitAsync(Tr.T("STATUS.CHECKING_OUT", ("branch", commit.ShortHash)),
                              repository => repository.CheckoutCommitAsync(commit.Hash),
                              Tr.T("STATUS.CHECKED_OUT", ("branch", commit.ShortHash)));
    }

    private async Task RevertCommitAsync(CommitInfo commit)
    {
        bool confirm = await Dialogs.ConfirmAsync(this, Tr.T("ACTIONS.REVERT_COMMIT"),
                                                  Tr.T("ACTIONS.REVERT_QUESTION", ("commit", commit.ShortHash),
                                                       ("subject", commit.Subject)),
                                                  Tr.T("ACTIONS.REVERT"));
        if (confirm)
            await RunGitAsync(Tr.T("ACTIONS.REVERTING", ("commit", commit.ShortHash)),
                              repository => repository.RevertAsync(commit.Hash),
                              Tr.T("ACTIONS.REVERTED", ("commit", commit.ShortHash)));
    }

    private async Task CherryPickAsync(CommitInfo commit)
    {
        bool confirm = await Dialogs.ConfirmAsync(this, Tr.T("ACTIONS.CHERRY_PICK_COMMIT"),
                                                  Tr.T("ACTIONS.CHERRY_PICK_QUESTION", ("commit", commit.ShortHash),
                                                       ("subject", commit.Subject)),
                                                  "Cherry-pick");
        if (confirm)
            await RunGitAsync(Tr.T("ACTIONS.CHERRY_PICKING", ("commit", commit.ShortHash)),
                              repository => repository.CherryPickAsync(commit.Hash),
                              Tr.T("ACTIONS.CHERRY_PICKED", ("commit", commit.ShortHash)));
    }

    // Tags

    private async Task ManageTagsAsync()
    {
        if (_repository == null)
            return;

        List<TagInfo> tags = await _repository.GetTagsAsync();
        (TagInfo? tag, string? action) = await Dialogs.ListActionsAsync(
            this, Tr.T("ACTIONS.TAGS_TITLE"), tags.Count == 0 ? Tr.T("ACTIONS.NO_TAGS") : Tr.T("ACTIONS.TAGS_LABEL"),
            tags,
            "ACTION.PUSH", "ACTION.PUSH_ALL_TAGS", "ACTION.DELETE", "ACTION.DELETE_REMOTE");
        if (action == null)
            return;

        if (action == "ACTION.PUSH_ALL_TAGS")
        {
            await RunGitAsync(Tr.T("ACTIONS.PUSHING_TAGS"), repository => repository.PushAllTagsAsync(),
                              Tr.T("ACTIONS.PUSHED_TAGS"));
            return;
        }

        if (tag == null)
            return;

        switch (action)
        {
            case "ACTION.PUSH":
                await RunGitAsync(Tr.T("ACTIONS.PUSHING_TAG", ("tag", tag.Name)),
                                  repository => repository.PushTagAsync(tag.Name),
                                  Tr.T("ACTIONS.PUSHED_TAG", ("tag", tag.Name)));
                break;
            case "ACTION.DELETE":
                if (await Dialogs.ConfirmAsync(this, Tr.T("ACTIONS.DELETE_TAG"),
                                               Tr.T("ACTIONS.DELETE_TAG_QUESTION", ("tag", tag.Name)),
                                               Tr.T("ACTION.DELETE")))
                    await RunGitAsync(Tr.T("ACTIONS.DELETING_TAG", ("tag", tag.Name)),
                                      repository => repository.DeleteTagAsync(tag.Name),
                                      Tr.T("ACTIONS.DELETED_TAG", ("tag", tag.Name)));
                break;
            case "ACTION.DELETE_REMOTE":
                if (await Dialogs.ConfirmAsync(this, Tr.T("ACTIONS.DELETE_TAG_REMOTE"),
                                               Tr.T("ACTIONS.DELETE_TAG_REMOTE_QUESTION", ("tag", tag.Name)),
                                               Tr.T("ACTION.DELETE_REMOTE")))
                    await RunGitAsync(Tr.T("ACTIONS.DELETING_TAG_REMOTE", ("tag", tag.Name)),
                                      repository => repository.DeleteRemoteTagAsync(tag.Name),
                                      Tr.T("ACTIONS.DELETED_TAG_REMOTE", ("tag", tag.Name)));
                break;
            default:
                break;
        }
    }

    // Stashes

    private async Task StashChangesAsync()
    {
        if (_status == null || !_status.HasChanges)
        {
            SetStatus(Tr.T("ACTIONS.NO_CHANGES_TO_STASH"), false);
            return;
        }

        (string Message, bool IncludeUntracked)? result = await Dialogs.StashAsync(this);
        if (result == null)
            return;

        await RunGitAsync(Tr.T("STATUS.STASHING"),
                          repository => repository.StashAsync(result.Value.Message, result.Value.IncludeUntracked),
                          Tr.T("ACTIONS.STASHED_CHANGES"));
    }

    private async Task ManageStashesAsync()
    {
        if (_repository == null)
            return;

        List<StashInfo> stashes = await _repository.GetStashesAsync();
        (StashInfo? stash, string? action) = await Dialogs.ListActionsAsync(
            this, Tr.T("ACTIONS.STASHES_TITLE"),
            stashes.Count == 0 ? Tr.T("ACTIONS.NOTHING_STASHED") : Tr.T("ACTIONS.STASHED_CHANGES_LABEL"), stashes,
            "ACTION.APPLY", "ACTION.APPLY_DROP", "ACTION.SHOW_CHANGES", "ACTION.DROP");
        if (stash == null || action == null)
            return;

        await RunStashActionAsync(stash, action);
    }

    private async Task RunStashActionAsync(StashInfo stash, string action)
    {
        if (_repository == null)
            return;

        switch (action)
        {
            case "ACTION.APPLY":
                await RunGitAsync(Tr.T("ACTIONS.APPLYING", ("stash", stash.Reference)),
                                  repository => repository.StashApplyAsync(stash.Reference),
                                  Tr.T("ACTIONS.APPLIED_STILL", ("stash", stash.Reference)));
                break;
            case "ACTION.APPLY_DROP":
                await RunGitAsync(Tr.T("ACTIONS.APPLYING", ("stash", stash.Reference)),
                                  repository => repository.StashPopAsync(stash.Reference),
                                  Tr.T("ACTIONS.APPLIED_DROPPED", ("stash", stash.Reference)));
                break;
            case "ACTION.SHOW_CHANGES":
            {
                MainTabs.SelectedIndex = 1;
                ClearCommitFiles();
                ShowCommitDiff(await _repository.GetStashDiffAsync(stash.Reference),
                               stash.Reference + "  " + stash.Message);
                break;
            }
            case "ACTION.DROP":
                if (await ConfirmIfAsync(_settings.Prompts.DroppingStashes, Tr.T("ACTIONS.DROP_STASH"),
                                         Tr.T("ACTIONS.DROP_QUESTION", ("stash", stash.Reference)),
                                         Tr.T("ACTION.DROP")))
                    await RunGitAsync(Tr.T("ACTIONS.DROPPING", ("stash", stash.Reference)),
                                      repository => repository.StashDropAsync(stash.Reference),
                                      Tr.T("ACTIONS.DROPPED", ("stash", stash.Reference)));
                break;
            default:
                break;
        }
    }

    // Merge and rebase

    private List<string> OtherBranchNames()
    {
        return _branches.Where(branch => !branch.IsCurrent).Select(branch => branch.Name).ToList();
    }

    // given: a branch picked already, from the branch box's menu; otherwise asked for
    private async Task MergeBranchAsync(string? given = null)
    {
        if (_status?.Branch == null)
        {
            SetStatus(Tr.T("ACTIONS.CHECK_OUT_BRANCH_FIRST"), true);
            return;
        }

        string? branch = given ?? await Dialogs.ChooseAsync(this, Tr.T("ACTIONS.MERGE"),
                                                            Tr.T("ACTIONS.MERGE_INTO", ("branch", _status.Branch)),
                                                            OtherBranchNames());
        if (branch == null)
            return;

        await RunGitAsync(Tr.T("ACTIONS.MERGING", ("branch", branch)), repository => repository.MergeAsync(branch),
                          Tr.T("ACTIONS.MERGED", ("branch", branch), ("into", _status.Branch)));
    }

    private async Task RebaseBranchAsync()
    {
        if (_status?.Branch == null)
        {
            SetStatus(Tr.T("ACTIONS.CHECK_OUT_BRANCH_FIRST"), true);
            return;
        }

        string current = _status.Branch;
        string? branch = await Dialogs.ChooseAsync(this, Tr.T("ACTIONS.REBASE"),
                                                   Tr.T("ACTIONS.REPLAY_ON", ("branch", current)),
                                                    OtherBranchNames());
        if (branch == null)
            return;

        bool confirm = await Dialogs.ConfirmAsync(this, Tr.T("ACTIONS.REBASE"),
                                                  Tr.T("ACTIONS.REBASE_QUESTION", ("branch", current),
                                                       ("onto", branch)),
                                                  Tr.T("ACTIONS.REBASE"));
        if (confirm)
            await RunGitAsync(Tr.T("ACTIONS.REBASING_BRANCH", ("branch", current)),
                              repository => repository.RebaseAsync(branch),
                              Tr.T("ACTIONS.REBASED", ("branch", current), ("onto", branch)));
    }

    // Operations stopped by conflicts

    private async Task UpdateOperationBannerAsync(RepositoryStatus status)
    {
        _operation = _repository == null ? OperationState.None : await _repository.GetOperationStateAsync();
        OperationBanner.IsVisible = _operation != OperationState.None;
        if (_operation == OperationState.None)
            return;

        int conflicts = status.Unstaged.Count(change => change.Kind == ChangeKind.Conflicted);
        string what = _operation switch
        {
            OperationState.Merge => Tr.T("ACTIONS.A_MERGE"),
            OperationState.Rebase => Tr.T("ACTIONS.A_REBASE"),
            OperationState.CherryPick => Tr.T("ACTIONS.A_CHERRY_PICK"),
            _ => Tr.T("ACTIONS.A_REVERT")
        };

        OperationText.Text = conflicts > 0
            ? Tr.Count("ACTIONS.STOPPED_ON_CONFLICTS", conflicts, ("what", what))
            : Tr.T("ACTIONS.WAITING", ("what", what));
        ContinueButton.IsEnabled = conflicts == 0 && !_busy;
    }

    private async Task ContinueOperationAsync()
    {
        OperationState operation = _operation;
        await RunGitAsync(Tr.T("ACTIONS.CONTINUING"), repository => repository.ContinueAsync(operation),
                          Tr.T("STATUS.DONE"));
    }

    private async Task AbortOperationAsync()
    {
        OperationState operation = _operation;
        bool confirm = await Dialogs.ConfirmAsync(this, Tr.T("ACTIONS.ABORT"),
                                                  Tr.T("ACTIONS.ABORT_QUESTION"),
                                                  Tr.T("ACTIONS.ABORT"));
        if (confirm)
            await RunGitAsync(Tr.T("ACTIONS.ABORTING"), repository => repository.AbortAsync(operation),
                              Tr.T("ACTIONS.ABORTED"));
    }

    // "ours" and "theirs" mean different branches in a merge and in a rebase, so the menu names them
    private void AddConflictItems(ContextMenu menu, FileChange change)
    {
        if (change.Kind != ChangeKind.Conflicted)
            return;

        (string ours, string theirs) = _operation == OperationState.Rebase
            ? (Tr.T("ACTIONS.TAKE_REBASED_ONTO"), Tr.T("ACTIONS.TAKE_YOUR_COMMIT"))
            : (Tr.T("ACTIONS.TAKE_CURRENT"), Tr.T("ACTIONS.TAKE_INCOMING"));

        AddMenuItem(menu, Tr.T("ACTIONS.RESOLVE_CONFLICTS"), () => ResolveInConflictViewAsync(change.Path));
        AddMenuItem(menu, ours, () => RunGitAsync(Tr.T("ACTIONS.RESOLVING"),
                                                  repository => repository.ResolveWithSideAsync(
                                                      new[] { change.Path }, true),
                                                  Tr.T("ACTIONS.RESOLVED", ("path", change.Path))));
        AddMenuItem(menu, theirs, () => RunGitAsync(Tr.T("ACTIONS.RESOLVING"),
                                                    repository => repository.ResolveWithSideAsync(
                                                        new[] { change.Path }, false),
                                                    Tr.T("ACTIONS.RESOLVED", ("path", change.Path))));
        AddMenuItem(menu, Tr.T("ACTIONS.MARK_RESOLVED"), () => RunGitAsync(Tr.T("ACTIONS.RESOLVING"),
                                                                repository => repository.MarkResolvedAsync(
                                                                    new[] { change.Path }),
                                                                Tr.T("ACTIONS.MARKED_RESOLVED",
                                                                     ("path", change.Path))));
        menu.Items.Add(new Separator());
    }

    private async Task ResolveInConflictViewAsync(string path)
    {
        if (_repository == null)
            return;

        ConflictFile? file = await _repository.GetConflictAsync(path);
        if (file == null)
        {
            SetStatus(Tr.T("ACTIONS.NO_MARKERS_LEFT", ("path", path)), false);
            return;
        }

        ConflictWindow window = new ConflictWindow(path, file, _operation == OperationState.Rebase,
                                                   _settings.Assistant.IsOn
                                                       ? block => SuggestConflictAsync(path, file, block)
                                                       : null);
        if (!await window.ShowDialog<bool>(this))
            return;

        string? whole = window.WholeFileText;
        await RunGitAsync(Tr.T("ACTIONS.SAVING", ("path", path)),
                          repository => whole != null ? repository.SaveResolvedTextAsync(path, whole)
                                                      : repository.SaveResolvedAsync(path, file),
                          Tr.T("ACTIONS.RESOLVED", ("path", path)));
    }

    // Asks before committing staged whitespace problems, when that check is on; false cancels the commit
    private async Task<bool> ConfirmWhitespaceAsync()
    {
        if (!_settings.CheckWhitespaceBeforeCommit || _repository == null)
            return true;

        List<string> problems = await _repository.CheckStagedWhitespaceAsync();
        if (problems.Count == 0)
            return true;

        string list = string.Join("\n", problems.Take(MAX_WARNINGS_LISTED).Select(problem => "• " + problem));
        if (problems.Count > MAX_WARNINGS_LISTED)
            list += "\n• " + Tr.T("LINE_ENDINGS.AND_MORE", ("count", problems.Count - MAX_WARNINGS_LISTED));

        return await Dialogs.ConfirmAsync(this, Tr.T("ACTIONS.WHITESPACE"),
                                          Tr.T("ACTIONS.WHITESPACE_PROBLEMS") + "\n\n" + list + "\n\n" +
                                              Tr.T("LINE_ENDINGS.COMMIT_ANYWAY_QUESTION"),
                                          Tr.T("LINE_ENDINGS.COMMIT_ANYWAY"));
    }

    // Repository settings

    private async Task RepositorySettingsAsync(string? path)
    {
        if (path == null || !Directory.Exists(path))
            return;

        GitRepository repository = new GitRepository(path);
        LineEndingPolicy current = await LineEndingRules.ReadAsync(path);
        await UpdateForkSafelyAsync(path, false, true);
        RemoteIdentity? origin = RemoteIdentity.Read(path);
        ForkSettings fork = _forkSettings.TryGetValue(path, out ForkSettings? known)
            ? known
            : await repository.GetForkSettingsAsync();
        Dialogs.ForkChoice forkChoice = origin == null
            ? new Dialogs.ForkChoice(null, string.Empty, fork.Target, Tr.T("ACTIONS.NO_ORIGIN"))
            : ForkChoiceFor(path, origin, fork);
        Dialogs.RepositorySettingsResult? result =
            await Dialogs.RepositorySettingsAsync(this, Path.GetFileName(path), current, forkChoice);
        if (result == null)
            return;

        if (result.Fork is { } target && target != fork.Target)
            await SaveForkTargetAsync(path, target);

        await LineEndingRules.WriteAsync(path, result.Policy, result.EditorConfig);
        string saved = result.Policy == LineEndingPolicy.Custom ? Tr.T("ACTIONS.LINE_ENDING_RULES_UNCHANGED")
                                                                 : Tr.T("ACTIONS.LINE_ENDING_RULES_SAVED");

        if (result.Normalize)
        {
            List<string> files = await repository.PreviewNormalizeAsync();
            if (files.Count == 0)
                saved += " " + Tr.T("ACTIONS.NO_FILES_NEED_NORMALIZING");
            else
            {
                string list = string.Join("\n", files.Take(MAX_FILES_LISTED).Select(file => "• " + file));
                if (files.Count > MAX_FILES_LISTED)
                    list += "\n• " + Tr.T("LINE_ENDINGS.AND_MORE", ("count", files.Count - MAX_FILES_LISTED));

                bool confirm = await Dialogs.ConfirmAsync(this, Tr.T("ACTIONS.NORMALIZE_LINE_ENDINGS"),
                                                          Tr.Count("ACTIONS.WILL_BE_NORMALIZED", files.Count) +
                                                              "\n\n" + list,
                                                          Tr.T("ACTIONS.NORMALIZE"));
                if (confirm)
                {
                    GitResult normalized = await repository.NormalizeAsync();
                    saved += " " + (normalized.Success ? Tr.T("ACTIONS.NORMALIZED_STAGED")
                                                       : Tr.T("ACTIONS.NORMALIZING_FAILED",
                                                              ("error", FirstLine(normalized.Message))));
                }
            }
        }

        SetStatus(saved, false);
        await RefreshAsync();
    }
}
