using Avalonia.Controls;
using Urras.Core.Git;
using Urras.Core.Localization;

namespace Urras.App;

// Bisect: start from History, then mark each checked-out commit good or bad from the banner
public partial class MainWindow
{
    private BisectState _bisect = BisectState.Inactive;

    private void InitializeBisect()
    {
        BisectGoodButton.Click += async (_, _) => await MarkBisectAsync(BisectMark.Good);
        BisectBadButton.Click += async (_, _) => await MarkBisectAsync(BisectMark.Bad);
        BisectSkipButton.Click += async (_, _) => await MarkBisectAsync(BisectMark.Skip);
        BisectStopButton.Click += async (_, _) => await RunGitAsync(Tr.T("BISECT.STOPPING_BISECT"),
                                                                    repository => repository.BisectResetAsync(),
                                                                    Tr.T("BISECT.BISECT_STOPPED_BACK_WHERE"));
    }

    private async Task UpdateBisectBannerAsync()
    {
        _bisect = _repository == null ? BisectState.Inactive : await _repository.GetBisectStateAsync();
        BisectBanner.IsVisible = _bisect.IsActive;
        if (!_bisect.IsActive)
            return;

        string? badHash = _bisect.FirstBad;
        bool found = badHash != null;
        BisectGoodButton.IsVisible = !found;
        BisectBadButton.IsVisible = !found;
        BisectSkipButton.IsVisible = !found;
        BisectStopButton.Content = found ? Tr.T("BISECT.FINISH") : Tr.T("BISECT.STOP_BISECT");
        CommitInfo? firstBad = _history.FirstOrDefault(commit => commit.Hash == badHash);
        string badText = firstBad == null ? (badHash == null ? string.Empty : Hashes.Short(badHash))
                                          : firstBad.ShortHash + "  " + firstBad.Subject;
        BisectText.Text = found
            ? Tr.T("BISECT.FOUND", ("commit", badText))
            : Tr.Count("BISECT.BISECTING", _bisect.Remaining);
    }

    private async Task MarkBisectAsync(BisectMark mark)
    {
        string name = mark.ToString().ToLowerInvariant();
        await RunGitAsync(Tr.T("BISECT.MARKING", ("name", name)), repository => repository.BisectMarkAsync(mark),
                          Tr.T("BISECT.MARKED", ("name", name)));
    }

    // History menu: one commit (known good, with HEAD as bad) or two selected commits (older good, newer bad)
    private void AddBisectItems(ContextMenu menu, CommitInfo commit)
    {
        if (_bisect.IsActive || commit.IsStash)
            return;

        List<CommitInfo> selected = HistoryList.SelectedItems?.OfType<CommitInfo>().ToList()
                                    ?? new List<CommitInfo>();
        if (selected.Count == 2)
        {
            List<CommitInfo> ordered = selected.OrderBy(item => _history.IndexOf(item)).ToList();
            AddMenuItem(menu, Tr.T("BISECT.BISECT_BETWEEN_TWO_SELECTED"),
                        () => StartBisectAsync(ordered[0].Hash, ordered[1].Hash));
            return;
        }

        AddMenuItem(menu, Tr.T("BISECT.BISECT_COMMIT_GOOD_CURRENT"),
                    () => StartBisectAsync("HEAD", commit.Hash));
    }

    private async Task StartBisectAsync(string bad, string good)
    {
        if (_status != null && (_status.Staged.Count > 0 ||
                                _status.Unstaged.Any(change => change.Kind != ChangeKind.Untracked)))
        {
            SetStatus(Tr.T("BISECT.COMMIT_STASH_YOUR_CHANGES"), true);
            return;
        }

        bool confirm = await Dialogs.ConfirmAsync(this, Tr.T("BISECT.BISECT"),
                                                  Tr.T("BISECT.EXPLAIN"), Tr.T("BISECT.START"));
        if (confirm)
            await RunGitAsync(Tr.T("BISECT.STARTING_BISECT"), repository => repository.BisectStartAsync(bad, good),
                              Tr.T("BISECT.BISECT_STARTED_TEST_CHECKED"));
    }
}
