using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Urras.Core.Accounts;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// The branch button and its picker: switch, filter, see pull requests, start a branch or merge one in
public partial class MainWindow
{
    private readonly BranchPickerView _branchPicker = new BranchPickerView();
    private readonly Flyout _branchFlyout = new Flyout
    {
        Placement = PlacementMode.BottomEdgeAlignedLeft,
        FlyoutPresenterClasses = { "picker" }
    };
    private (PlatformClient Client, RemoteIdentity Remote)? _pullSource;

    private void InitializeBranchPicker()
    {
        _branchFlyout.Content = _branchPicker;
        BranchButton.Click += async (_, _) => await OpenBranchPickerAsync();
        // Right-click on the current branch, as in GitHub Desktop: rename, copy its name or delete it
        BranchButton.ContextRequested += (_, e) =>
        {
            e.Handled = true;
            if (_branches.FirstOrDefault(branch => branch.IsCurrent && !branch.IsRemote) is { } current)
                BranchMenu(current).Open(BranchButton);
        };
        _branchPicker.BranchMenuRequested += (branch, row) => BranchMenu(branch, picker: true).Open(row);

        _branchPicker.BranchChosen += branch => AfterClosing(() => SwitchToBranchAsync(branch));
        _branchPicker.NewBranchRequested += () => AfterClosing(CreateBranchAsync);
        _branchPicker.MergeRequested += () => AfterClosing(() => MergeBranchAsync());
        _branchPicker.PullRequestsRequested += () => _ = LoadPickerPullRequestsAsync();
        _branchPicker.OptionsChanged += async () =>
        {
            _settings.Save();
            if (_settings.BranchPicker.CompareWithDefault && _repository != null &&
                _branchPicker.DefaultBranch is { } shownDefault)
                await CountNotInDefaultAsync(_repository, _branchPicker.Branches, shownDefault);
            _branchPicker.Refresh();
        };
        _branchPicker.CreatePullRequestRequested += () => AfterClosing(OpenNewPullRequestAsync);
        _branchPicker.PullRequestChosen += pull => AfterClosing(async () =>
        {
            if (_pullSource is { } source)
                await CheckOutPullRequestAsync(source.Client, source.Remote, pull);
        });
    }

    // A branch's own menu; from the picker it also offers switching to it and merging it into the current one
    private ContextMenu BranchMenu(BranchInfo branch, bool picker = false)
    {
        ContextMenu menu = new ContextMenu();
        string current = _branches.FirstOrDefault(other => other.IsCurrent)?.Name ?? string.Empty;
        string local = branch.IsRemote ? BranchLists.LocalName(branch.Name) : branch.Name;
        void Add(string text, Func<Task> action)
        {
            MenuItem item = new MenuItem { Header = text };
            item.Click += (_, _) => AfterClosing(action);
            menu.Items.Add(item);
        }

        if (picker && !branch.IsCurrent)
        {
            Add(Tr.T("BRANCH_MENU.SWITCH", ("branch", local)), () => SwitchToBranchAsync(branch));
            if (current.Length > 0)
                Add(Tr.T("BRANCH_MENU.MERGE", ("branch", branch.Name), ("current", current)),
                    () => MergeBranchAsync(branch.Name));
            menu.Items.Add(new Separator());
        }

        if (!branch.IsRemote)
            Add(Tr.T("BRANCH_MENU.RENAME"), () => RenameBranchAsync(branch.Name));
        Add(Tr.T("BRANCH_MENU.COPY_NAME"), () => CopyAsync(branch.Name));
        menu.Items.Add(CopyPathMenu(branch, local));
        if (!branch.IsRemote)
        {
            menu.Items.Add(new Separator());
            Add(Tr.T("BRANCH_MENU.DELETE"), () => DeleteBranchAsync(branch.Name));
        }

        return menu;
    }

    // Where the branch is: folder and branch, its web page and owner:branch (the last two need a website remote)
    private MenuItem CopyPathMenu(BranchInfo branch, string local)
    {
        MenuItem copy = new MenuItem { Header = Tr.T("BRANCH_MENU.COPY_PATH") };
        if (_repository == null)
            return copy;
        string folder = _repository.Path;
        void Add(string header, string text)
        {
            MenuItem item = new MenuItem { Header = header };
            ToolTip.SetTip(item, text);
            item.Click += (_, _) => AfterClosing(() => CopyAsync(text));
            copy.Items.Add(item);
        }

        Add(Tr.T("BRANCH_MENU.FOLDER_AND_BRANCH"), folder + " @ " + local);
        // The remote it's on: its upstream's, the remote branch's own, else origin
        string? upstream = branch.IsRemote ? branch.Name : branch.Upstream;
        string remoteName = upstream != null && upstream.Contains('/') ? upstream[..upstream.IndexOf('/')] : "origin";
        string remoteBranch = upstream != null && upstream.Contains('/') ? upstream[(upstream.IndexOf('/') + 1)..]
                                                                          : local;
        if (RemoteIdentity.ReadAll(folder).TryGetValue(remoteName, out RemoteIdentity? remote))
        {
            Add(Tr.T("BRANCH_MENU.ON_WEBSITE"), remote.BranchAddress(remoteBranch));
            Add(Tr.T("BRANCH_MENU.OWNER_BRANCH"), remote.Owner + ":" + remoteBranch);
        }

        return copy;
    }

    private void AfterClosing(Func<Task> action)
    {
        _branchFlyout.Hide();
        _ = action();
    }

    // Reads when each branch last changed and which were used lately, then opens the picker
    private async Task OpenBranchPickerAsync()
    {
        if (_repository == null)
            return;

        GitRepository repository = _repository;
        // Counted on this list, so a refresh meanwhile can't swap in one without the counts
        IReadOnlyList<BranchInfo> branches = _branches;
        Task<string> defaultBranch = repository.GetDefaultBranchAsync();
        Task<List<string>> recent = repository.GetRecentBranchesAsync();
        Task<Dictionary<string, DateTimeOffset>> dates = repository.GetBranchDatesAsync();
        await Task.WhenAll(defaultBranch, recent, dates);
        if (!ReferenceEquals(repository, _repository))
            return;

        _branchPicker.Options = _settings.BranchPicker;
        _branchPicker.Show(branches, defaultBranch.Result, recent.Result, dates.Result);
        _branchFlyout.ShowAt(BranchButton);

        // Counting can take seconds on a big repository, so the badges join the open list when they're ready
        await Task.WhenAll(repository.CountUnpublishedAsync(branches),
                           CountNotInDefaultAsync(repository, branches, defaultBranch.Result));
        if (ReferenceEquals(repository, _repository) && ReferenceEquals(_branchPicker.Branches, branches))
            _branchPicker.Refresh();
    }

    // What merging each branch into the default would bring in; compared with the local default when there is one
    private async Task CountNotInDefaultAsync(GitRepository repository, IReadOnlyList<BranchInfo> branches,
                                              string defaultBranch)
    {
        if (!_settings.BranchPicker.CompareWithDefault)
            return;
        bool local = branches.Any(branch => !branch.IsRemote && branch.Name == defaultBranch);
        string baseName = local ? defaultBranch : "origin/" + defaultBranch;
        Dictionary<string, int> counts = await repository.CountNotInAsync(baseName);
        foreach (BranchInfo branch in branches)
        {
            string name = branch.IsRemote ? BranchLists.LocalName(branch.Name) : branch.Name;
            if (branch.Name != baseName && name != defaultBranch &&
                counts.TryGetValue(branch.Name, out int count))
                branch.NotInDefault = count;
        }
    }

    // Pull requests of the repository changes go to (a fork's parent, unless chosen otherwise)
    private async Task LoadPickerPullRequestsAsync()
    {
        _pullSource = null;
        (PlatformClient? client, RemoteIdentity? remote) = await PlatformForRepositoryAsync();
        if (remote == null)
        {
            _branchPicker.ShowPullRequests(Tr.T("BRANCH_PICKER.PULL_REQUESTS"), Array.Empty<PlatformPullRequest>(),
                                           Tr.T("BRANCH_PICKER.REPOSITORY_HAS_NO_REMOTE"));
            return;
        }

        string heading = Tr.T("BRANCH_PICKER.PULL_REQUESTS_2", ("owner", remote.Owner), ("name", remote.Name));
        if (client == null)
        {
            string signIn = Tr.T("BRANCH_PICKER.SIGN_UNDER_ACCOUNTS_SEE", ("platform", PlatformNameFor(remote.Host)));
            _branchPicker.ShowPullRequests(heading, Array.Empty<PlatformPullRequest>(), signIn);
            return;
        }

        try
        {
            List<PlatformPullRequest> pulls =
                await PlatformClient.SafelyAsync(() => client.GetPullRequestsAsync(remote.Owner, remote.Name));
            _pullSource = (client, remote);
            _branchPicker.ShowPullRequests(heading, pulls, null);
        }
        catch (PlatformException exception)
        {
            _branchPicker.ShowPullRequests(heading, Array.Empty<PlatformPullRequest>(),
                                           Tr.T("BRANCH_PICKER.COULDN_LIST_THEM", ("error", exception.Message)));
        }
    }
}
