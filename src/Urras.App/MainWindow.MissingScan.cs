using Urras.Core.Git;
using Urras.Core.Settings;

namespace Urras.App;

// Looks through the drives for repositories whose folders are gone, and moves, removes or re-creates them
public partial class MainWindow
{
    // Later than the update check, so the two don't start together
    private static readonly TimeSpan SCAN_DELAY = TimeSpan.FromSeconds(8);
    private bool _scanning;

    private void InitializeMissingScan()
    {
        ScanMissingButton.Click += async (_, _) => await ScanForMissingAsync(null);
        FindMissingItem.Click += async (_, _) => await ScanForMissingAsync(null);
        Opened += async (_, _) =>
        {
            await Task.Delay(SCAN_DELAY);
            await ScanInBackgroundAsync();
        };
    }

    private List<string> MissingRepositories()
    {
        return _settings.Repositories.Where(path => !Directory.Exists(path)).ToList();
    }

    private Dictionary<string, string> MissingAddresses(IEnumerable<string> missing)
    {
        Dictionary<string, string> addresses = new Dictionary<string, string>();
        foreach (string path in missing)
        {
            if (CloneAddressOf(path) is { } address)
                addresses[path] = address;
        }

        return addresses;
    }

    // found: a background scan's results, shown straight away; otherwise the window starts at the drive list
    private async Task ScanForMissingAsync(List<MissingMatch>? found)
    {
        List<string> missing = MissingRepositories();
        if (missing.Count == 0)
        {
            SetStatus("Every repository in the list is where Urras expects it.", false);
            return;
        }

        MissingScanWindow window = new MissingScanWindow(_settings, missing, MissingAddresses(missing), found);
        MissingScanResult? result = await window.ShowDialog<MissingScanResult?>(this);
        _settings.Save();
        if (result != null)
            await ApplyScanAsync(result);
    }

    // Quietly, with the drives ticked last time; asks only when something was found
    private async Task ScanInBackgroundAsync()
    {
        List<string> missing = MissingRepositories();
        if (!_settings.ScanForMissingOnStart || missing.Count == 0 || _scanning)
            return;

        _scanning = true;
        List<string> roots = RepositoryScan.Places().Select(place => place.Path)
            .Concat(_settings.ScanExtraFolders.Where(Directory.Exists))
            .Where(path => !_settings.ScanSkippedDrives.Contains(path, StringComparer.OrdinalIgnoreCase)).ToList();
        Dictionary<string, string> addresses = MissingAddresses(missing);
        List<string> known = _settings.Repositories.Where(Directory.Exists).ToList();
        List<MissingMatch> matches = await Task.Run(() =>
            RepositoryScan.Search(missing, addresses, known, roots, false).Matches);
        _scanning = false;
        if (matches.Any(match => match.Candidates.Count > 0))
            await ScanForMissingAsync(matches);
        else
            SetStatus("The start-up scan found none of the missing repositories.", false);
    }

    private async Task ApplyScanAsync(MissingScanResult result)
    {
        foreach ((string missing, string found) in result.Moves)
        {
            _settings.MoveRepository(missing, found);
            _tabs.Move(missing, found);
            _places.Remove(missing);
        }

        foreach (string missing in result.Removes)
        {
            _settings.RemoveRepository(missing);
            await ForgetTabAsync(missing);
        }

        _settings.Save();
        List<string> failed = new List<string>();
        foreach (string missing in result.Recreates)
        {
            if (!await RecreateAsync(missing))
                failed.Add(Path.GetFileName(missing.TrimEnd('/', '\\')));
        }

        BuildRepositoryTree();
        int done = result.Moves.Count + result.Removes.Count + result.Recreates.Count - failed.Count;
        SetStatus(failed.Count > 0 ? "Couldn't re-create " + string.Join(", ", failed) + "."
                                   : "Updated " + done + (done == 1 ? " repository." : " repositories."),
                  failed.Count > 0);
        if (_repository?.Path is { } open)
            await OpenRepositoryAsync(result.Moves.TryGetValue(open, out string? moved) ? moved : open);
    }

    // Clones it again when its remote is known, else an empty repository at the old path
    private async Task<bool> RecreateAsync(string missing)
    {
        if (CloneAddressOf(missing) is { } address)
        {
            string busy = "Cloning " + address + "…";
            SetBusy(true, busy);
            GitResult cloned = await GitRepository.CloneAsync(address, missing, null, CloneStatus(busy));
            SetBusy(false, null);
            return cloned.Success;
        }

        try
        {
            return (await GitRepository.InitAsync(missing)).Success;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
