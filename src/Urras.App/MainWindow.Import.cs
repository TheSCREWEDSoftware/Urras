using Avalonia.Controls;
using Urras.Core.Accounts;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// Bringing many repositories in at once: from a folder, from GitHub Desktop, or cloned from a GitHub account
public partial class MainWindow
{
    private void ShowImportMenu()
    {
        ContextMenu menu = new ContextMenu();
        AddMenuItem(menu, Tr.T("IMPORT.ALL_REPOSITORIES_FOLDER"), ImportFromFolderAsync);
        AddMenuItem(menu, Tr.T("IMPORT.REPOSITORIES_GITHUB_DESKTOP"), ImportFromGitHubDesktopAsync);
        AddMenuItem(menu, Tr.T("IMPORT.FORK_CHOICES_GITHUB_DESKTOP"), () => ImportDesktopForkChoicesAsync(false));
        AddMenuItem(menu, Tr.T("IMPORT.CLONE_YOUR_ACCOUNTS"), CloneFromAccountAsync);
        menu.Open(ImportButton);
    }

    private async Task ImportFromFolderAsync()
    {
        string? folder = await PickFolderAsync(Tr.T("IMPORT.CHOOSE_FOLDER_SEARCH_REPOSITORIES"));
        if (folder == null)
            return;

        SetStatus(Tr.T("IMPORT.LOOKING_REPOSITORIES", ("folder", folder)), false);
        List<string> found = await Task.Run(() => RepositoryImport.FindUnder(folder));
        await AddFoundAsync(found, Tr.T("IMPORT.NO_REPOSITORIES_FOUND_SEARCHED", ("folder", folder)));
    }

    private async Task ImportFromGitHubDesktopAsync()
    {
        List<string> found = await Task.Run(() => RepositoryImport.FromGitHubDesktop());
        await AddFoundAsync(found, Tr.T("IMPORT.COULDN_FIND_GITHUB_DESKTOP"));
        await ImportDesktopForkChoicesAsync(true);
    }

    // GitHub Desktop's fork choices, for repositories without one in Urras; quiet means silent when none were taken
    private async Task ImportDesktopForkChoicesAsync(bool quiet)
    {
        Dictionary<string, ForkTarget> choices = await Task.Run(() => RepositoryImport.GitHubDesktopForkChoices());
        int taken = 0;
        foreach (string path in _settings.Repositories.ToList())
        {
            if (!choices.TryGetValue(path.TrimEnd('\\', '/'), out ForkTarget target) || !Directory.Exists(path))
                continue;

            GitRepository repository = new GitRepository(path);
            ForkSettings current = await repository.GetForkSettingsAsync();
            if (current.Target != ForkTarget.Unset)
                continue;
            // A parent Urras only guessed isn't saved with the choice; one the user confirmed stays
            await repository.SaveForkSettingsAsync(current.Confirmed ? current.Parent : null, target);
            taken++;
        }

        _forkSettings.Clear();
        UpdateViewOnlineButton();
        if (taken > 0)
            SetStatus(Tr.Count("IMPORT.TOOK_FORK_CHOICES", taken), false);
        else if (!quiet)
            SetStatus(choices.Count == 0 ? Tr.T("IMPORT.GITHUB_DESKTOP_HAS_NO")
                                         : Tr.T("IMPORT.EVERY_FORK_GITHUB_DESKTOP"),
                      false);
    }

    // Lets the user untick some, then adds the rest; ones already in the list show greyed out below, each part A-Z
    private async Task AddFoundAsync(List<string> found, string noneMessage)
    {
        if (found.Count == 0)
        {
            SetStatus(noneMessage, true);
            await Dialogs.NoticeAsync(this, Tr.T("IMPORT.ADD_REPOSITORIES"), noneMessage);
            return;
        }

        bool Known(string path) => _settings.Repositories.Contains(path, RepositoryLayout.PathComparer);
        int known = found.Count(Known);
        if (known == found.Count)
        {
            string all = Tr.Count("IMPORT.ALL_ALREADY_THERE", found.Count);
            SetStatus(all, false);
            await Dialogs.NoticeAsync(this, Tr.T("IMPORT.ADD_REPOSITORIES"), all);
            return;
        }

        List<string> sorted = found.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
        string label = known == 0
            ? Tr.Count("IMPORT.FOUND_TO_ADD", found.Count)
            : Tr.T("IMPORT.FOUND_SOME_KNOWN", ("count", found.Count - known), ("known", known));
        List<string>? chosen = await Dialogs.ChooseManyAsync(this, Tr.T("IMPORT.ADD_REPOSITORIES"), label, sorted,
                                                             Tr.T("IMPORT.ADD"),
                                                             unavailable: Known,
                                                             unavailableHeading: Tr.T("IMPORT.ALREADY_URRAS"));
        if (chosen == null)
            return;

        int added = chosen.Count(path => _settings.AddRepository(path));
        _settings.Save();
        BuildRepositoryTree();
        SetStatus(Tr.Count("IMPORT.ADDED", added), false);
    }

    private async Task CloneFromAccountAsync()
    {
        List<Account> accounts = _accounts?.Accounts.ToList() ?? new List<Account>();
        Account? account = accounts.FirstOrDefault();
        if (accounts.Count > 1)
        {
            string? which = await Dialogs.ChooseAsync(this, Tr.T("CLONE.CLONE"), Tr.T("IMPORT.WHICH_ACCOUNT"),
                                                      accounts.Select(item => item.ToString()));
            account = accounts.FirstOrDefault(item => item.ToString() == which);
        }

        PlatformClient? client = account == null ? null : await _accounts!.ClientAsync(account);
        if (client == null)
        {
            SetStatus(Tr.T("IMPORT.ADD_ACCOUNT_FIRST_ACCOUNTS"), true);
            return;
        }

        List<PlatformRepository> repositories;
        try
        {
            SetStatus(Tr.T("IMPORT.ASKING_YOUR_REPOSITORIES", ("client", client.PlatformName)), false);
            repositories = await PlatformClient.SafelyAsync(() => client.GetRepositoriesAsync());
        }
        catch (PlatformException exception)
        {
            SetStatus(Tr.T("IMPORT.COULDN_LIST_YOUR_REPOSITORIES", ("exception", exception.Message)), true);
            return;
        }

        // Ones already cloned somewhere in the list start unticked
        HashSet<string> cloned = _settings.Repositories.Select(RemoteIdentity.Read)
                                          .Where(remote => remote != null)
                                          .Select(remote => (remote!.Owner + "/" + remote.Name).ToLowerInvariant())
                                          .ToHashSet();
        List<PlatformRepository>? chosen = await Dialogs.ChooseManyAsync(
            this, Tr.T("IMPORT.CLONE", ("client", client.PlatformName)),
            Tr.Count("IMPORT.ON_YOUR_ACCOUNT", repositories.Count),
            repositories, Tr.T("IMPORT.CHOOSE_FOLDER"),
            repository => !cloned.Contains(repository.FullName.ToLowerInvariant()));
        if (chosen == null || chosen.Count == 0)
            return;

        string? parent = await PickFolderAsync(Tr.T("IMPORT.CHOOSE_WHERE_CLONE_THEM"));
        if (parent == null)
            return;

        // Each goes into parent/Owner/Name, so forks of the same project don't collide
        List<string> failed = new List<string>();
        int done = 0;
        foreach (PlatformRepository repository in chosen)
        {
            string owner = repository.FullName.Split('/')[0];
            if (!RepositoryImport.IsPlainFolderName(owner) || !RepositoryImport.IsPlainFolderName(repository.Name))
            {
                failed.Add(Tr.T("IMPORT.UNUSABLE_FOLDER_NAME", ("repository", repository.FullName)));
                continue;
            }

            string target = Path.Combine(parent, owner, repository.Name);
            string busy = Tr.T("IMPORT.CLONING_COUNTED", ("repository", repository.FullName), ("done", ++done),
                               ("total", chosen.Count));
            SetBusy(true, busy);
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            {
                if (RepositoryImport.IsRepository(target))
                    _settings.AddRepository(target);
                else
                    failed.Add(Tr.T("IMPORT.FOLDER_NOT_EMPTY", ("repository", repository.FullName)));
                continue;
            }

            GitResult result = await GitRepository.CloneAsync(repository.CloneUrl, target, null, CloneStatus(busy));
            if (result.Success)
                _settings.AddRepository(target);
            else
                failed.Add(repository.FullName);
        }

        SetBusy(false, null);
        _settings.Save();
        BuildRepositoryTree();
        SetStatus(failed.Count == 0 ? Tr.Count("IMPORT.CLONED_INTO", chosen.Count, ("folder", parent))
                                    : Tr.T("IMPORT.COULDNT_CLONE", ("names", string.Join(", ", failed))),
                                    failed.Count > 0);
    }
}
