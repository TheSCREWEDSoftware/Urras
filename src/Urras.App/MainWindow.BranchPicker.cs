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

        _branchPicker.BranchChosen += branch => AfterClosing(() => SwitchToBranchAsync(branch));
        _branchPicker.NewBranchRequested += () => AfterClosing(CreateBranchAsync);
        _branchPicker.MergeRequested += () => AfterClosing(MergeBranchAsync);
        _branchPicker.PullRequestsRequested += () => _ = LoadPickerPullRequestsAsync();
        _branchPicker.CreatePullRequestRequested += () => AfterClosing(OpenNewPullRequestAsync);
        _branchPicker.PullRequestChosen += pull => AfterClosing(async () =>
        {
            if (_pullSource is { } source)
                await CheckOutPullRequestAsync(source.Client, source.Remote, pull);
        });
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
        Task<string> defaultBranch = repository.GetDefaultBranchAsync();
        Task<List<string>> recent = repository.GetRecentBranchesAsync();
        Task<Dictionary<string, DateTimeOffset>> dates = repository.GetBranchDatesAsync();
        // Branches not published yet show how many commits they'd send, as the repository list does
        Task unpublished = repository.CountUnpublishedAsync(_branches);
        await Task.WhenAll(defaultBranch, recent, dates, unpublished);
        if (!ReferenceEquals(repository, _repository))
            return;

        _branchPicker.Show(_branches, defaultBranch.Result, recent.Result, dates.Result);
        _branchFlyout.ShowAt(BranchButton);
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
