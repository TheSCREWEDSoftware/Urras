using Urras.Core.Accounts;
using Urras.Core.Git;
using Urras.Core.Settings;

namespace Urras.App;

// Repositories that belong to someone else say whose they are in the list, such as "by azerothcore"
public partial class MainWindow
{
    // The signed-in accounts' organisations and groups, which count as yours too
    private readonly HashSet<string> _ownOrganizations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    // The owner of the remote the branch follows, when it's none of your accounts or their organisations
    private string? ForeignOwner(string path, RepositorySummary summary)
    {
        if (_accounts == null || _accounts.Accounts.Count == 0)
            return null;
        string remote = summary.UpstreamRemote ?? RemoteIdentity.ORIGIN;
        if (!RemoteIdentity.ReadAll(path).TryGetValue(remote, out RemoteIdentity? identity))
            return null;
        bool yours = _accounts.Accounts.Any(account => string.Equals(account.Username, identity.Owner,
                                                                     StringComparison.OrdinalIgnoreCase)) ||
                     _ownOrganizations.Contains(identity.Owner);
        return yours ? null : identity.Owner;
    }

    private void ShowSummary(RepositoryNode node, string path, RepositorySummary summary)
    {
        node.ApplySummary(summary, ForeignOwner(path, summary));
    }

    // Asked once at start and after Options, so an organisation's repositories don't read as someone else's
    private async Task LoadOwnOrganizationsAsync()
    {
        if (_accounts == null)
            return;
        HashSet<string> found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Account account in _accounts.Accounts.ToList())
        {
            try
            {
                if (await _accounts.ClientAsync(account) is { } client)
                    found.UnionWith((await client.GetOrganizationsAsync()).Select(organization => organization.Login));
            }
            catch (Exception exception) when (exception is PlatformException or HttpRequestException or
                                                  TaskCanceledException)
            {
                // Offline or signed out: organisation repositories show their owner until the next try
            }
        }

        if (found.SetEquals(_ownOrganizations))
            return;
        _ownOrganizations.Clear();
        _ownOrganizations.UnionWith(found);
        foreach ((string key, RepositoryNode node) in _repositoryNodes)
        {
            if (node.Path != null && _summaries.TryGetValue(key, out RepositorySummary? summary))
                ShowSummary(node, node.Path, summary);
        }
    }
}
