using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// "Can't find this repository": locate it, clone it again into the same folder, or take it off the list
public partial class MainWindow
{
    private string? _missingPath;

    private void InitializeMissingPanel()
    {
        LocateButton.Click += async (_, _) => await LocateMissingAsync();
        CloneAgainButton.Click += async (_, _) => await CloneMissingAgainAsync();
        RemoveMissingButton.Click += async (_, _) => await RemoveMissingAsync();
    }

    // Shows the panel in place of the tabs when the folder is gone; true when it did
    private bool ShowIfMissing(string? path)
    {
        bool missing = path != null && !Directory.Exists(path);
        _missingPath = missing ? path : null;
        MissingPanel.IsVisible = missing;
        MainTabs.IsVisible = !missing;
        if (!missing)
            return false;

        string name = Path.GetFileName(path!.TrimEnd('/', '\\'));
        string? address = CloneAddressOf(path);
        MissingTitle.Text = Tr.T("MISSING.FIND", ("name", name));
        MissingText.Text = Tr.T("MISSING.LAST_SEEN", ("path", path)) + " " +
                           (address != null ? Tr.T("MISSING.LOCATE_OR_CLONE", ("address", address))
                                            : Tr.T("MISSING.LOCATE_OR_REMOVE"));
        CloneAgainButton.IsVisible = address != null;
        ShowEmptyState();
        RepositoryTitle.Text = Tr.T("MISSING.MISSING", ("name", name));
        ShowWindowTitle(name);
        return true;
    }

    private string? CloneAddressOf(string path)
    {
        string key = RepositoryLayout.Normalize(path);
        return _settings.CloneAddresses.TryGetValue(key, out string? address) ? address : null;
    }

    private async Task LocateMissingAsync()
    {
        if (_missingPath is not { } missing || await PickFolderAsync(Tr.T("MISSING.WHERE_IS_IT_NOW",
                                                                          ("name", Path.GetFileName(missing))))
                is not { } folder)
            return;

        string? root = await GitRepository.FindRootAsync(folder);
        if (root == null)
        {
            SetStatus(Tr.T("MISSING.NOT_GIT_REPOSITORY", ("folder", folder)), true);
            return;
        }

        _settings.MoveRepository(missing, root);
        _settings.Save();
        _tabs.Move(missing, root);
        _places.Remove(missing);
        BuildRepositoryTree();
        await OpenRepositoryAsync(root);
    }

    private async Task CloneMissingAgainAsync()
    {
        if (_missingPath is not { } missing || CloneAddressOf(missing) is not { } address)
            return;

        string busy = Tr.T("STATUS.CLONING", ("address", address));
        SetBusy(true, busy);
        GitResult result = await GitRepository.CloneAsync(address, missing, null, CloneStatus(busy));
        SetBusy(false, null);
        if (ReportResult(result, Tr.T("MISSING.CLONED", ("missing", missing))))
            await OpenRepositoryAsync(missing);
    }

    private async Task RemoveMissingAsync()
    {
        if (_missingPath is not { } missing)
            return;

        _settings.RemoveRepository(missing);
        _settings.Save();
        BuildRepositoryTree();
        await ForgetTabAsync(missing);
    }
}
