using Urras.Core.Git;
using Urras.Core.Localization;

namespace Urras.App;

// Submodules and worktrees, from the Branch menu
public partial class MainWindow
{
    private async Task ManageSubmodulesAsync()
    {
        if (_repository == null)
            return;

        List<SubmoduleInfo> modules = await _repository.GetSubmodulesAsync();
        string label = modules.Count == 0 ? Tr.T("MODULES.REPOSITORY_HAS_NO_SUBMODULES") : "Submodules:";
        (SubmoduleInfo? module, string? action) = await Dialogs.ListActionsAsync(
            this, Tr.T("MODULES.SUBMODULES"), label, modules, "ACTION.OPEN_URRAS", "ACTION.OPEN_FOLDER",
            "ACTION.UPDATE_ALL", "ACTION.ADD_SUBMODULE");
        string root = _repository.Path;

        switch (action)
        {
            case "ACTION.OPEN_URRAS" when module != null:
                await OpenSubmoduleAsync(Path.Combine(root, module.Path), module);
                break;
            case "ACTION.OPEN_FOLDER" when module != null:
                await Report(SystemShell.OpenFolder(Path.Combine(root, module.Path)));
                break;
            case "ACTION.UPDATE_ALL":
                await RunGitAsync(Tr.T("MODULES.UPDATING_SUBMODULES"), repository => repository.UpdateSubmodulesAsync(),
                                  Tr.T("MODULES.SUBMODULES_CHECKED_OUT_THEIR"));
                break;
            case "ACTION.ADD_SUBMODULE":
                await AddSubmoduleAsync();
                break;
            default:
                break;
        }
    }

    private async Task OpenSubmoduleAsync(string folder, SubmoduleInfo module)
    {
        if (module.State == SubmoduleState.NotInitialized)
        {
            SetStatus(Tr.T("MODULES.NOT_CHECKED_OUT_USE", ("module", module.Path)), true);
            return;
        }

        await AddAndOpenRepositoryAsync(folder);
    }

    private async Task AddSubmoduleAsync()
    {
        string? url = await Dialogs.PromptAsync(this, Tr.T("MODULES.ADD_SUBMODULE"), Tr.T("MODULES.REPOSITORY_URL"));
        if (url == null)
            return;

        string name = url.TrimEnd('/');
        name = name[(name.LastIndexOfAny(new[] { '/', '\\', ':' }) + 1)..];
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            name = name[..^".git".Length];

        string? path = await Dialogs.PromptAsync(this, Tr.T("MODULES.ADD_SUBMODULE"),
                                                 Tr.T("MODULES.FOLDER_INSIDE", ("name", name)),
                                                 "libs/" + name);
        if (path == null)
            return;

        await RunGitAsync(Tr.T("MODULES.ADDING_SUBMODULE", ("path", path)),
                          repository => repository.AddSubmoduleAsync(url, path),
                          Tr.T("MODULES.ADDED_COMMIT_RECORD_SUBMODULE", ("path", path)));
    }

    private async Task ManageWorktreesAsync()
    {
        if (_repository == null)
            return;

        List<WorktreeInfo> worktrees = await _repository.GetWorktreesAsync();
        (WorktreeInfo? worktree, string? action) = await Dialogs.ListActionsAsync(
            this, Tr.T("WORKTREES.WORKTREES"), Tr.T("WORKTREES.HELP"),
            worktrees, "ACTION.OPEN_URRAS", "ACTION.NEW_WORKTREE", "ACTION.REMOVE_ASK", "ACTION.FORGET_MISSING_ONES");

        switch (action)
        {
            case "ACTION.OPEN_URRAS" when worktree != null && !worktree.IsPrunable:
                await AddAndOpenRepositoryAsync(worktree.Path);
                break;
            case "ACTION.NEW_WORKTREE":
                await AddWorktreeAsync();
                break;
            case "ACTION.REMOVE_ASK" when worktree != null:
                await RemoveWorktreeAsync(worktree);
                break;
            case "ACTION.FORGET_MISSING_ONES":
                await RunGitAsync(Tr.T("WORKTREES.PRUNING"), repository => repository.PruneWorktreesAsync(),
                                  Tr.T("WORKTREES.FORGOT"));
                break;
            default:
                break;
        }
    }

    private async Task AddWorktreeAsync()
    {
        if (_repository == null)
            return;

        List<string> branches = _branches.Where(branch => !branch.IsRemote && !branch.IsCurrent)
                                         .Select(branch => branch.Name).ToList();
        string newBranch = Tr.T("WORKTREES.A_NEW_BRANCH");
        string? choice = await Dialogs.ChooseAsync(this, Tr.T("WORKTREES.NEW"), Tr.T("WORKTREES.BRANCH_TO_CHECK_OUT"),
                                                   branches.Prepend(newBranch));
        if (choice == null)
            return;

        bool create = choice == newBranch;
        string? branch = create ? await Dialogs.PromptAsync(this, Tr.T("WORKTREES.NEW"),
                                                            Tr.T("WORKTREES.NEW_BRANCH_NAME")) : choice;
        if (branch == null)
            return;

        string? parent = await PickFolderAsync(Tr.T("WORKTREES.CHOOSE_WHERE"));
        if (parent == null)
            return;

        string folder = Path.Combine(parent, Path.GetFileName(_repository.Path) + "-" + branch.Replace('/', '-'));
        if (await RunGitAsync(Tr.T("WORKTREES.CREATING"),
                              repository => repository.AddWorktreeAsync(folder, branch, create),
                              Tr.T("WORKTREES.CREATED", ("folder", folder))))
            await AddAndOpenRepositoryAsync(folder);
    }

    private async Task RemoveWorktreeAsync(WorktreeInfo worktree)
    {
        if (worktree.IsMain)
        {
            SetStatus(Tr.T("WORKTREES.MAIN_CANT_BE_REMOVED"), true);
            return;
        }

        if (!await ConfirmIfAsync(_settings.Prompts.RemovingWorktrees, Tr.T("WORKTREES.REMOVE"),
                                  Tr.T("WORKTREES.REMOVE_QUESTION", ("folder", worktree.Path)), Tr.T("MAIN.REMOVE")))
            return;

        await RunGitAsync(Tr.T("WORKTREES.REMOVING"), repository => repository.RemoveWorktreeAsync(worktree.Path, true),
                          Tr.T("WORKTREES.REMOVED", ("folder", worktree.Path)));
    }
}
