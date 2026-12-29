using Urras.Core.Git;
using Urras.Core.Localization;

namespace Urras.App;

// Quick Launch (Ctrl+P): repositories, branches and commands in one searchable list
public partial class MainWindow
{
    private const int CHANGES_TAB = 0;

    private async Task ShowQuickLaunchAsync()
    {
        QuickItem? item = await new QuickLaunchWindow(QuickItems()).ShowDialog<QuickItem?>(this);
        if (item != null)
            await item.Run();
    }

    private List<QuickItem> QuickItems()
    {
        List<QuickItem> items = new List<QuickItem>();
        foreach (string path in _settings.Repositories)
        {
            if (_repository == null || !string.Equals(path, _repository.Path, StringComparison.OrdinalIgnoreCase))
                items.Add(new QuickItem(Path.GetFileName(path) + "  ·  " + path, "repository",
                                        () => AddAndOpenRepositoryAsync(path)));
        }

        if (_repository != null)
        {
            foreach (BranchInfo branch in _branches.Where(branch => !branch.IsCurrent))
            {
                items.Add(new QuickItem(Tr.T("QUICK.SWITCH_TO", ("branch", branch.Name)),
                                        branch.IsRemote ? Tr.T("QUICK.REMOTE_BRANCH") : "branch",
                                        () => SwitchFromQuickLaunchAsync(branch)));
            }

            AddCommand(items, Tr.T("QUICK.FETCH"),
                       () => RunGitAsync(Tr.T("SYNC.FETCHING_2"), repository => repository.FetchAsync(),
                                                         Tr.T("SYNC.FETCHED")));
            AddCommand(items, Tr.T("QUICK.PULL"),
                       () => RunGitAsync(Tr.T("SYNC.PULLING_2"), repository => repository.PullAsync(),
                                         Tr.T("SYNC.PULLED")));
            AddCommand(items, Tr.T("QUICK.PUSH"),
                       () => RunGitAsync(Tr.T("SYNC.PUSHING_2"), repository => repository.PushAsync(),
                                         Tr.T("SYNC.PUSHED")));
            AddCommand(items, Tr.T("QUICK.COMMIT"), () =>
            {
                MainTabs.SelectedIndex = CHANGES_TAB;
                SummaryBox.Focus();
                return Task.CompletedTask;
            });
            AddCommand(items, Tr.T("QUICK.HISTORY"), () =>
            {
                MainTabs.SelectedIndex = HISTORY_TAB;
                return Task.CompletedTask;
            });
            AddCommand(items, Tr.T("QUICK.SEARCH_HISTORY"), () =>
            {
                MainTabs.SelectedIndex = HISTORY_TAB;
                SearchBox.Focus();
                return Task.CompletedTask;
            });
            AddCommand(items, Tr.T("QUICK.NEW_BRANCH"), CreateBranchAsync);
            AddCommand(items, Tr.T("QUICK.RENAME_BRANCH"), () => RenameBranchAsync());
            AddCommand(items, Tr.T("QUICK.DELETE_BRANCH"), () => DeleteBranchAsync());
            AddCommand(items, Tr.T("QUICK.REMOTES"), ManageRemotesAsync);
            AddCommand(items, Tr.T("QUICK.CLEAN_UP_BRANCHES"), CleanUpBranchesAsync);
            AddCommand(items, Tr.T("QUICK.APPLY_PATCH"), ApplyPatchAsync);
            AddCommand(items, Tr.T("QUICK.MERGE_BRANCH_CURRENT_ONE"), () => MergeBranchAsync());
            AddCommand(items, Tr.T("QUICK.REBASE_CURRENT_BRANCH_ONTO"), RebaseBranchAsync);
            AddCommand(items, Tr.T("QUICK.COMPARE_BRANCH"), CompareWithBranchAsync);
            AddCommand(items, Tr.T("QUICK.CREATE_PULL_REQUEST"), OpenNewPullRequestAsync);
            AddCommand(items, Tr.T("QUICK.PULL_REQUESTS"), ShowPullRequestsAsync);
            AddCommand(items, Tr.T("QUICK.STASH_CHANGES"), StashChangesAsync);
            AddCommand(items, Tr.T("QUICK.STASHES"), ManageStashesAsync);
            AddCommand(items, Tr.T("QUICK.TAGS"), ManageTagsAsync);
            AddCommand(items, Tr.T("QUICK.REFLOG_FIND_LOST_COMMITS"), ShowReflogAsync);
            AddCommand(items, Tr.T("QUICK.SUBMODULES"), ManageSubmodulesAsync);
            AddCommand(items, Tr.T("QUICK.WORKTREES"), ManageWorktreesAsync);
            AddCommand(items, Tr.T("QUICK.GIT_LFS"), ManageLfsAsync);
            AddCommand(items, Tr.T("QUICK.REPOSITORY_SETTINGS"), () => RepositorySettingsAsync(_repository.Path));
            string folder = _repository.Path;
            AddCommand(items, Tr.T("QUICK.OPEN_FILE_EXPLORER"), () => Report(SystemShell.OpenFolder(folder)));
            AddCommand(items, Tr.T("QUICK.OPEN_TERMINAL"),
                       () => Report(SystemShell.OpenShell(_settings.Shell, folder)));
            AddCommand(items, Tr.T("QUICK.OPEN", ("editorName", EditorName)),
                       () => Report(SystemShell.OpenInEditor(_settings.Editor, folder)));
            AddCommand(items, Tr.T("QUICK.REFRESH"), RefreshAsync);
            AddCommand(items, Tr.T("QUICK.COMMANDS"), ManageCommandsAsync);
            AddCommand(items, Tr.T("QUICK.STATISTICS"), ShowStatisticsAsync);
            foreach (Urras.Core.Commands.CustomCommand command in _settings.CustomCommands
                         .Where(command => command.Scope == Urras.Core.Commands.CommandScope.Repository))
                items.Add(new QuickItem(command.Name, Tr.T("QUICK.YOUR_COMMAND"),
                                        () => RunCustomCommandAsync(command, CurrentContext())));
        }

        AddCommand(items, Tr.T("QUICK.ADD_REPOSITORY"), AddRepositoryAsync);
        AddCommand(items, Tr.T("QUICK.CLONE"), CloneRepositoryAsync);
        AddCommand(items, Tr.T("QUICK.IMPORT_ALL_REPOSITORIES_FOLDER"), ImportFromFolderAsync);
        AddCommand(items, Tr.T("QUICK.IMPORT_REPOSITORIES_GITHUB_DESKTOP"), ImportFromGitHubDesktopAsync);
        AddCommand(items, Tr.T("QUICK.CLONE_YOUR_ACCOUNTS"), CloneFromAccountAsync);
        AddCommand(items, Tr.T("QUICK.ACCOUNTS"), ManageAccountsAsync);
        AddCommand(items, Tr.T("QUICK.NOTIFICATIONS"), ShowNotificationsAsync);
        AddCommand(items, Tr.T("QUICK.SETTINGS"), OpenSettingsAsync);
        return items;
    }

    private static void AddCommand(List<QuickItem> items, string title, Func<Task> run)
    {
        items.Add(new QuickItem(title, "command", run));
    }

    private Task SwitchFromQuickLaunchAsync(BranchInfo branch)
    {
        return SwitchToBranchAsync(branch);
    }
}
