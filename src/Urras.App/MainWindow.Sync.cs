using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Urras.Core.Git;
using Urras.Core.Localization;

namespace Urras.App;

// The sync button, like GitHub Desktop's: publish, pull, push or fetch, with the other actions in the menu beside it
public partial class MainWindow
{
    private const int SYNC_DETAIL_MINUTES = 1;
    private const int SPIN_FRAME_MS = 16;
    private const double SPIN_DEGREES_PER_FRAME = 6;
    private const double FULL_TURN = 360;

    // 16 by 16 outlines: an arrow up, an arrow down, and two arrows going round for fetch
    private static readonly Geometry UpArrow = Geometry.Parse("M8,13.5 L8,2.5 M3.5,7 L8,2.5 L12.5,7");
    private static readonly Geometry DownArrow = Geometry.Parse("M8,2.5 L8,13.5 M3.5,9 L8,13.5 L12.5,9");
    private static readonly Geometry FetchArrows = Geometry.Parse(
        "M13.5,8 A5.5,5.5 0 0 1 3.7,11.4 M2.5,8 A5.5,5.5 0 0 1 12.3,4.6 " +
        "M12.5,1.8 L12.5,4.8 L9.5,4.8 M3.5,14.2 L3.5,11.2 L6.5,11.2");

    // Keeps "Last fetched 5 minutes ago" current between refreshes
    private readonly DispatcherTimer _syncDetailTimer = new DispatcherTimer
    {
        Interval = TimeSpan.FromMinutes(SYNC_DETAIL_MINUTES)
    };

    // Turns the icon while Git works
    private readonly DispatcherTimer _spinTimer = new DispatcherTimer
    {
        Interval = TimeSpan.FromMilliseconds(SPIN_FRAME_MS)
    };

    private readonly RotateTransform _spin = new RotateTransform();
    private bool _syncing;
    // Without a remote the button offers Publish repository instead
    private bool _hasRemote = true;
    // Ahead and behind only because the branch's commits were rewritten: Sync offers to force push
    private bool _rewritten;
    // Repositories whose remote answered "Repository not found": Sync offers to publish them again
    private readonly HashSet<string> _missingRemotes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private bool RemoteMissing => _repository != null && _missingRemotes.Contains(_repository.Path);

    // Notes a gone origin from a failed answer; a fetch, pull or push that worked (reached) shows it's back
    private async Task NoteRemoteAsync(string path, GitResult result, bool reached)
    {
        if (result.Success)
        {
            if (reached)
                _missingRemotes.Remove(path);
            return;
        }

        // A deleted fork remote fails "fetch --all" too, but only a gone origin is worth publishing again
        if (MissingRemote.IsMissing(result.Message) &&
            await new GitRepository(path).RemoteNamedInAsync(result.Message) == RepositoryPublisher.REMOTE)
            _missingRemotes.Add(path);
    }
    private SyncState? _sync;
    private DateTimeOffset? _lastFetched;

    private void InitializeSync()
    {
        SyncButton.Click += async (_, _) => await RunSyncAsync(_sync?.Kind ?? SyncKind.Fetch);
        SyncMenuButton.Click += (_, _) => ShowSyncMenu();
        _syncDetailTimer.Tick += (_, _) => ShowSync(_status, _lastFetched);
        _syncDetailTimer.Start();
        SyncIcon.RenderTransform = _spin;
        _spinTimer.Tick += (_, _) => _spin.Angle = (_spin.Angle + SPIN_DEGREES_PER_FRAME) % FULL_TURN;
        ShowSync(null, null);
    }

    private async Task RunSyncAsync(SyncKind kind)
    {
        if (_repository == null || _busy)
            return;
        if (kind == SyncKind.PublishRepository)
        {
            await PublishRepositoryAsync(RemoteMissing);
            return;
        }
        if (kind == SyncKind.ForcePush && !await ConfirmForcePushAsync())
            return;

        StartSyncAnimation(kind);
        try
        {
            _lastGitResult = null;
            await RunSyncStepAsync(kind);
            // A fetch, pull or push that reached the remote shows it exists again
            if (_repository != null && _lastGitResult is { } answer)
            {
                await NoteRemoteAsync(_repository.Path, answer, true);
                ShowSync(_status, _lastFetched);
            }
        }
        finally
        {
            StopSyncAnimation();
        }
    }

    // "Pushing to origin…" with the icon turning and the bar running, until Git is done
    private void StartSyncAnimation(SyncKind kind)
    {
        string remote = SyncState.Remote(_status?.Upstream) ?? "origin";
        _syncing = true;
        SyncTitle.Text = kind switch
        {
            SyncKind.Pull => Tr.T("SYNC.PULLING", ("remote", remote)),
            SyncKind.Push => Tr.T("SYNC.PUSHING", ("remote", remote)),
            SyncKind.Publish => Tr.T("SYNC.PUBLISHING", ("remote", remote)),
            SyncKind.ForcePush => Tr.T("SYNC.FORCE_PUSHING", ("remote", remote)),
            _ => Tr.T("SYNC.FETCHING", ("remote", remote))
        };
        SyncDetail.Text = Tr.T("SYNC.WORKING_TAKE_MOMENT");
        // Like GitHub Desktop, every action shows the arrows going round while it runs
        SyncIcon.Data = FetchArrows;
        SyncProgress.IsIndeterminate = true;
        SyncProgress.IsVisible = true;
        _spinTimer.Start();
    }

    private void StopSyncAnimation()
    {
        _syncing = false;
        _spinTimer.Stop();
        _spin.Angle = 0;
        SyncProgress.IsVisible = false;
        ShowSync(_status, _lastFetched);
    }

    private async Task RunSyncStepAsync(SyncKind kind)
    {
        switch (kind)
        {
            case SyncKind.Pull:
            {
                await RunGitAsync(Tr.T("SYNC.PULLING_2"), repository => repository.PullAsync(ReportSyncProgress),
                                  Tr.T("SYNC.PULLED"));
                break;
            }
            case SyncKind.Push:
            case SyncKind.Publish:
            {
                await RunGitAsync(kind == SyncKind.Publish ? Tr.T("SYNC.PUBLISHING_2") : Tr.T("SYNC.PUSHING_2"),
                                  repository => repository.PushAsync(ReportSyncProgress),
                                  kind == SyncKind.Publish ? Tr.T("SYNC.PUBLISHED") : Tr.T("SYNC.PUSHED"));
                break;
            }
            case SyncKind.ForcePush:
            {
                await RunGitAsync(Tr.T("SYNC.FORCE_PUSHING_2"),
                                  repository => repository.PushAsync(ReportSyncProgress, true),
                                  Tr.T("SYNC.PUSHED_REMOTE_NOW_HAS"));
                break;
            }
            default:
            {
                await RunGitAsync(Tr.T("SYNC.FETCHING_2"),
                                  repository => repository.FetchAsync(false, ReportSyncProgress),
                                  Tr.T("SYNC.FETCHED"));
                break;
            }
        }
    }

    // Called by Git's output reader, off the interface thread: "Writing objects 45%" and the bar filling up
    private void ReportSyncProgress(string line)
    {
        if (GitProgress.Parse(line) is not { } progress)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!_syncing)
                return;
            SyncDetail.Text = progress.ToString();
            SyncProgress.IsIndeterminate = false;
            SyncProgress.Value = progress.Percent;
        });
    }

    // The actions the main button isn't showing right now
    private void ShowSyncMenu()
    {
        string remote = SyncState.Remote(_status?.Upstream) ?? "origin";
        bool publish = _status is { IsDetached: false, Upstream: null };
        ContextMenu menu = new ContextMenu();
        if (!_hasRemote)
        {
            AddMenuItem(menu, Tr.T("SYNC.MENU_PUBLISH_REPOSITORY"), () => PublishRepositoryAsync(false));
            menu.Open(SyncMenuButton);
            return;
        }
        if (RemoteMissing)
            AddMenuItem(menu, Tr.T("SYNC.MENU_PUBLISH_AGAIN"), () => PublishRepositoryAsync(true));

        SyncKind shown = _sync?.Kind ?? SyncKind.Fetch;
        if (shown != SyncKind.Fetch)
            AddMenuItem(menu, Tr.T("SYNC.FETCH", ("remote", remote)), () => RunSyncAsync(SyncKind.Fetch));
        if (shown != SyncKind.Pull && !publish)
            AddMenuItem(menu, Tr.T("NO_CHANGES.PULL_BUTTON", ("remote", remote)), () => RunSyncAsync(SyncKind.Pull));
        if (shown != SyncKind.Push && shown != SyncKind.Publish)
            AddMenuItem(menu,
                        publish ? Tr.T("NO_CHANGES.PUBLISH_BRANCH") : Tr.T("NO_CHANGES.PUSH_BUTTON",
                                                                           ("remote", remote)),
                        () => RunSyncAsync(publish ? SyncKind.Publish : SyncKind.Push));
        // A diverged branch can always replace the remote's, after a warning
        if (shown != SyncKind.ForcePush && _status is { Ahead: > 0, Behind: > 0 })
            AddMenuItem(menu, Tr.T("SYNC.FORCE_PUSH_REMOTE", ("remote", remote)),
                        () => RunSyncAsync(SyncKind.ForcePush));
        // A published branch can be proposed straight away, as GitHub Desktop offers after a push
        if (!publish && _status is { IsDetached: false })
        {
            menu.Items.Add(new Separator());
            AddMenuItem(menu, Tr.T("SYNC.CREATE_PULL_REQUEST_CTRL"), OpenNewPullRequestAsync);
        }
        menu.Open(SyncMenuButton);
    }

    // Always confirmed; the warning is stronger when the remote has commits that aren't copies of these
    private async Task<bool> ConfirmForcePushAsync()
    {
        string upstream = _status?.Upstream ?? Tr.T("SYNC.THE_REMOTE_BRANCH");
        int theirs = _status?.Behind ?? 0;
        int mine = _status?.Ahead ?? 0;
        string message = _rewritten
            ? Tr.T("SYNC.REPLACE_REWRITTEN", ("upstream", upstream), ("theirs", theirs), ("mine", mine))
            : Tr.T("SYNC.REPLACE_LOSING", ("upstream", upstream), ("theirs", theirs));
        return await Dialogs.ConfirmAsync(this, Tr.T("SYNC.FORCE_PUSH"), message, Tr.T("SYNC.FORCE_PUSH"));
    }

    private void ShowSync(RepositoryStatus? status, DateTimeOffset? lastFetched)
    {
        _lastFetched = lastFetched;
        if (_syncing)
            return;
        if (status == null)
        {
            _sync = null;
            SyncTitle.Text = Tr.T("MAIN.FETCH_ORIGIN");
            SyncDetail.Text = Tr.T("MAIN.NO_REPOSITORY");
            SyncIcon.Data = FetchArrows;
            SyncBadge.IsVisible = false;
            ToolTip.SetTip(SyncButton, null);
            BranchCaption.Text = Tr.T("MAIN.CURRENT_BRANCH");
            BranchCounts.Text = string.Empty;
            BranchCountsBadge.IsVisible = false;
            return;
        }

        _sync = SyncState.For(status, lastFetched, DateTimeOffset.Now, _hasRemote, _rewritten, RemoteMissing);
        BranchCaption.Text = SyncState.BranchCaption(lastFetched, DateTimeOffset.Now);
        bool counts = SyncState.BranchHasCounts(status);
        string unpublished = SyncState.UnpublishedCounts(status);
        BranchCountsBadgeText.Text = counts ? SyncState.BranchCounts(status) : unpublished;
        BranchCountsBadge.IsVisible = counts || unpublished.Length > 0;
        ToolTip.SetTip(BranchCountsBadge, unpublished.Length > 0
            ? Tr.Count("SYNC.UNPUBLISHED", status.Unpublished)
            : null);
        BranchCounts.Text = counts ? string.Empty : SyncState.BranchCounts(status);
        SyncTitle.Text = _sync.Title;
        SyncDetail.Text = _sync.Detail;
        SyncIcon.Data = _sync.Kind switch
        {
            SyncKind.Pull => DownArrow,
            SyncKind.Push or SyncKind.Publish or SyncKind.PublishRepository or SyncKind.ForcePush => UpArrow,
            _ => FetchArrows
        };
        SyncBadgeText.Text = _sync.Badge;
        SyncBadge.IsVisible = _sync.Badge.Length > 0;
        ToolTip.SetTip(SyncButton, _sync.Kind switch
        {
            SyncKind.Pull => Tr.T("SYNC.BRING_COMMITS_REMOTE"),
            SyncKind.Push => Tr.T("SYNC.SEND_YOUR_COMMITS_REMOTE"),
            SyncKind.Publish => Tr.T("SYNC.PUBLISH_BRANCH_OTHERS_SEE"),
            SyncKind.PublishRepository => Tr.T("SYNC.MAKE_REPOSITORY_GITHUB_GITLAB"),
            SyncKind.ForcePush => Tr.T("SYNC.YOUR_COMMITS_WERE_REWRITTEN"),
            _ => Tr.T("SYNC.FETCH_LATEST_CHANGES_REMOTE")
        });
    }
}
