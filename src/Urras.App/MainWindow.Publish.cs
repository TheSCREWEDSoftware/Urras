using Urras.Core.Accounts;
using Urras.Core.Git;
using Urras.Core.Localization;

namespace Urras.App;

// Publish repository: make it on GitHub (or GitLab, Gitea), add it as origin and push, like GitHub Desktop
public partial class MainWindow
{
    // again: the remote's repository was deleted, so its old name and owner are offered and origin is pointed anew
    private async Task PublishRepositoryAsync(bool again = false)
    {
        if (_repository == null || _accounts == null || _busy)
            return;

        List<(Account Account, PlatformClient Client)> choices = new List<(Account Account, PlatformClient Client)>();
        foreach (Account account in _accounts.Accounts)
        {
            try
            {
                if (await _accounts.ClientAsync(account) is { CanCreateRepositories: true } client)
                    choices.Add((account, client));
            }
            catch (PlatformException)
            {
                // An account whose token can't be renewed is left out; Options shows it needs signing in again
            }
        }

        if (choices.Count == 0)
        {
            SetStatus(Tr.T("PUBLISH.SIGN_GITHUB_GITLAB_GITEA"), true);
            await OpenOptionsAsync(OptionsWindow.AccountsSection);
            return;
        }

        string name = _repository.Name;
        string? owner = null;
        if (again && await _repository.GetRemoteUrlAsync(RepositoryPublisher.REMOTE) is { } url &&
            MissingRemote.OwnerAndName(url) is { } old)
            (owner, name) = old;

        PublishRepositoryWindow window = new PublishRepositoryWindow(choices, name, SignInAgainAsync, owner);
        if (await window.ShowDialog<PlatformRepository?>(this) is not { } online)
            return;

        // A brand-new repository has nothing to push yet; it's connected and the first commit can be published
        bool hasCommits = await _repository.HasCommitsAsync();
        StartSyncAnimation(SyncKind.Publish);
        try
        {
            if (await RunGitAsync(Tr.T("PUBLISH.PUBLISHING", ("online", online.FullName)),
                              repository => RepositoryPublisher.ConnectAsync(repository, online, ReportSyncProgress),
                              hasCommits
                                  ? Tr.T("PUBLISH.PUBLISHED", ("online", online.FullName))
                                  : Tr.T("PUBLISH.MADE_COMMIT_SOMETHING_PUBLISH", ("online", online.FullName))))
                _missingRemotes.Remove(_repository.Path);
        }
        finally
        {
            StopSyncAnimation();
        }
    }
}
