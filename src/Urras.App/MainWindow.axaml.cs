using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Urras.Core.Accounts;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

public partial class MainWindow : Window
{
    // An error window shows at most this many of Git's lines; the Git log has them all
    private const int MAX_ERROR_LINES = 20;
    private bool _showingGitError;
    // History shows this many commits, raised by Show more; back to the default for another repository
    private int _historyLimit = GitRepository.DEFAULT_HISTORY_LIMIT;
    private string? _historyLimitPath;
    // Narrower than this, History marks unpushed commits with an arrow
    private const double NARROW_HISTORY_WIDTH = 900;
    private const int MAX_LOG_CHARACTERS = 200000;
    private const string GITHUB_APP_PAGE = "https://github.com/settings/connections/applications/";

    private static IBrush ErrorBrush => ThemeBrushes.Error;
    private static IBrush NormalBrush => ThemeBrushes.Text;

    private readonly AppSettings _settings;
    private readonly StringBuilder _log = new StringBuilder();
    private GitRepository? _repository;
    private RepositoryStatus? _status;
    // What the status bar last said about the branch, so another repository's replaces it but a message doesn't
    private string? _describedStatus;
    // The repository open when the status bar was last set; a message about another one is out of date
    private string? _statusRepository;
    private List<BranchInfo> _branches = new List<BranchInfo>();
    private bool _busy;
    private bool _refreshing;
    private bool _refreshPending;
    private bool _suppressSelection;
    private bool _updatingDiffMode;
    private string? _changesDiffText;
    private string? _commitDiffText;

    public MainWindow()
    {
        InitializeComponent();
        InitializeTitleBar();
        InitializeUpdates();
        InitializeSubmoduleBanner();
        ShowMoreHistoryButton.Click += async (_, _) =>
        {
            _historyLimit += GitRepository.DEFAULT_HISTORY_LIMIT;
            await RefreshAsync();
        };
        // A narrow history marks unpushed commits with an arrow instead of "Not pushed", leaving room for summaries
        HistoryList.SizeChanged += (_, size) => HistoryList.Classes.Set("narrow",
                                                                        size.NewSize.Width < NARROW_HISTORY_WIDTH);
        // Always in the taskbar, whatever styles say about other windows, so it can't get lost behind them
        Classes.Add(MAIN_CLASS);
        ShowInTaskbar = true;
        StartupLog.Step("Window layout loaded");

        _settings = AppSettings.Load();
        StartupLog.Step("Settings read");
        GitRunner.CommandFinished += OnGitCommandFinished;

        AddRepositoryButton.Click += async (_, _) => await AddRepositoryAsync();
        CloneButton.Click += async (_, _) => await CloneRepositoryAsync();
        ImportButton.Click += (_, _) => ShowImportMenu();
        RemoveRepositoryButton.Click += async (_, _) => await RemoveSelectedAsync();

        InitializeSync();
        InitializeFileMenu();
        InitializeExit();
        InitializeMissingPanel();
        InitializeMissingScan();
        InitializePinnedBar();
        InitializeWorktreeSwitcher();
        RefreshButton.Click += async (_, _) => await RefreshAsync();

        InitializeBranchPicker();

        UnstagedList.SelectionChanged += async (_, _) => await OnFileSelectedAsync(UnstagedList, StagedList, false);
        StagedList.SelectionChanged += async (_, _) => await OnFileSelectedAsync(StagedList, UnstagedList, true);
        UnstagedList.DoubleTapped += async (_, _) => await StageSelectedAsync();
        StagedList.DoubleTapped += async (_, _) => await UnstageSelectedAsync();

        StageAllButton.Click += async (_, _) => await RunGitAsync(Tr.T("STATUS.STAGING"), StageAllOrTrackedAsync);
        UnstageAllButton.Click += async (_, _) => await RunGitAsync(Tr.T("STATUS.UNSTAGING"),
                                                                    repository => repository.UnstageAllAsync());
        StageSelectedButton.Click += async (_, _) => await StageSelectedAsync();
        UnstageSelectedButton.Click += async (_, _) => await UnstageSelectedAsync();
        DiscardButton.Click += async (_, _) => await DiscardSelectedAsync();

        AmendBox.Click += async (_, _) => await OnAmendToggledAsync();
        CommitButton.Click += async (_, _) => await CommitAsync();

        HistoryList.SelectionChanged += async (_, _) => await OnCommitSelectedAsync();
        LogToggle.Click += (_, _) =>
        {
            LogBox.IsVisible = LogToggle.IsChecked == true;
            if (LogBox.IsVisible)
                ScrollLogToEnd();
        };

        DiffModeBox.SelectedIndex = (int)_settings.DiffView;
        CommitDiffModeBox.SelectedIndex = (int)_settings.DiffView;
        DiffModeBox.SelectionChanged += (_, _) => OnDiffModeChanged(DiffModeBox);
        CommitDiffModeBox.SelectionChanged += (_, _) => OnDiffModeChanged(CommitDiffModeBox);

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Closed += (_, _) => GitRunner.CommandFinished -= OnGitCommandFinished;
        DiffMarks.MarkClicked += index => ScrollNearTop(DiffList, index);
        CommitDiffMarks.MarkClicked += index => ScrollNearTop(CommitDiffList, index);

        InitializeBasics();
        InitializeDiffOptions();
        InitializeActions();
        InitializeHistoryTools();
        InitializeManageTools();
        InitializeLineStaging();
        InitializeBisect();
        InitializeAccounts();
        InitializeForks();
        InitializeWatching();
        ApplyPreferences();
        InitializeCoAuthors();
        InitializeAssistant();
        InitializeRepositoryTree();
        UpdateButtons();
        StartupLog.Step("Main window set up");
    }

    // Refresh

    private async Task RefreshAsync()
    {
        if (_refreshing)
        {
            _refreshPending = true;
            return;
        }

        _refreshing = true;
        try
        {
            do
            {
                _refreshPending = false;
                await RefreshOnceAsync();
            } while (_refreshPending);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private async Task RefreshOnceAsync()
    {
        if (_repository == null)
        {
            ShowEmptyState();
            return;
        }

        if (ShowIfMissing(_repository.Path))
        {
            SetStatus(Tr.T("STATUS.NO_LONGER_EXISTS", ("repository", _repository.Path)), true);
            return;
        }

        MarkRefreshed();
        try
        {
            string? selectedCommit = (HistoryList.SelectedItem as CommitInfo)?.Hash;

            // Independent reads, so they run side by side
            Task<RepositoryStatus> statusTask = _repository.GetStatusAsync();
            Task<List<BranchInfo>> branchesTask = _repository.GetBranchesAsync();
            if (_historyLimitPath != _repository.Path)
            {
                _historyLimitPath = _repository.Path;
                _historyLimit = GitRepository.DEFAULT_HISTORY_LIMIT;
            }

            Task<List<CommitInfo>> historyTask = _repository.GetHistoryAsync(
                _historyLimit, _historyFilter, _settings.HistoryAllBranches);
            Task<DateTimeOffset?> fetchedTask = _repository.GetLastFetchedAsync();
            Task<List<string>> remotesTask = _repository.GetRemotesAsync();
            Task<HashSet<string>> unpushedTask = _repository.GetUnpushedAsync();
            await Task.WhenAll(statusTask, branchesTask, historyTask, fetchedTask, remotesTask, unpushedTask);
            _hasRemote = remotesTask.Result.Count > 0;
            RepositoryStatus status = statusTask.Result;
            List<BranchInfo> branches = branchesTask.Result;
            List<CommitInfo> history = historyTask.Result;
            // A full page means there may be older commits
            ShowMoreHistoryButton.IsVisible = history.Count >= _historyLimit;
            // Without a remote the current branch's commits are marked "Local only" instead of "Not pushed"
            foreach (CommitInfo commit in history)
            {
                commit.IsUnpushed = unpushedTask.Result.Contains(commit.Hash);
                commit.IsLocalOnly = !_hasRemote;
            }

            // An unchanged history keeps its list, so the scroll position and selection stay put
            string historySignature = (_historyFilter == null ? "all\n" : "search\n") + HistorySignature(history);
            bool historyChanged = historySignature != _historySignature ||
                                  !ReferenceEquals(HistoryList.ItemsSource, _history);
            if (!historyChanged)
                history = _history;
            // A search leaves gaps between commits, so the graph is only drawn for the full history
            else if (_historyFilter == null)
            {
                CommitGraph.Assign(history);
                GraphView.LaneWidth = GraphView.LaneWidthFor(history.Select(commit => commit.Graph?.Width ?? 0)
                                                                    .DefaultIfEmpty(0).Max());
            }
            _historySignature = historySignature;
            await ApplyLineEndingWarningsAsync(status);
            await UpdateOperationBannerAsync(status);
            _status = status;
            UpdateUndoBar();
            _history = history;
            UpdateSearchState();
            await UpdateBisectBannerAsync();
            _ = LearnPicturesAsync(history);

            _suppressSelection = true;
            try
            {
                RepositoryTitle.Text = status.IsDetached ? Tr.T("STATUS.DETACHED_TITLE",
                                                                ("repository", _repository.Name)) : _repository.Name;
                ShowWindowTitle(_repository.Name, _repository.Path);
                // A remote added since the repository opened (published, cloned, added by hand) shows here too
                UpdateViewOnlineButton();
                ToolTip.SetTip(RepositoryTitle, _repository.Path);
                ShowFileLists();

                List<BranchInfo> ordered = branches.Where(branch => !branch.IsRemote)
                    .Concat(branches.Where(branch => branch.IsRemote)).ToList();
                _branches = ordered;
                BranchButtonText.Text = status.IsDetached ? Tr.T("STATUS.DETACHED_BUTTON")
                                                          : status.Branch ?? Tr.T("MAIN.NO_BRANCH");
                UpdateWorktreeButton();

                // Only a branch that's both ahead and behind can have been rewritten, so the check is rarely run
                _rewritten = status is { Ahead: > 0, Behind: > 0 } && await _repository.IsRewriteOfUpstreamAsync();
                ShowSync(status, fetchedTask.Result);
                await ShowSubmoduleAsync(status);

                if (historyChanged)
                {
                    HistoryList.ItemsSource = history;
                    HistoryList.SelectedItem = history.FirstOrDefault(commit => commit.Hash == selectedCommit);
                }
            }
            finally
            {
                _suppressSelection = false;
            }

            if (UnstagedList.SelectedItem is FileChange unstaged)
                await ShowFileDiffAsync(unstaged, false);
            else if (StagedList.SelectedItem is FileChange staged)
                await ShowFileDiffAsync(staged, true);
            else
                ShowChangesDiff(null, string.Empty);

            await UpdateSummaryAsync(_repository.Path, true);
            await LoadTemplateAsync();
            UpdateHints();

            if (!_busy && (StatusText.Text == Tr.T("MAIN.READY") || StatusText.Text == _describedStatus ||
                           _statusRepository != _repository.Path))
            {
                _describedStatus = DescribeStatus(status);
                SetStatus(_describedStatus, false);
            }
        }
        catch (GitException exception)
        {
            SetStatus(FirstLine(exception.Message), true);
        }

        UpdateButtons();
        RestorePendingTab();
    }

    private void ShowEmptyState()
    {
        _suppressSelection = true;
        _status = null;
        _history = new List<CommitInfo>();
        ClearCommitFiles();
        OperationBanner.IsVisible = false;
        SubmoduleBanner.IsVisible = false;
        RepositoryTitle.Text = Tr.T("MAIN.NO_REPOSITORY");
        ShowWindowTitle(null);
        ToolTip.SetTip(RepositoryTitle, null);
        UnstagedList.ItemsSource = null;
        StagedList.ItemsSource = null;
        HistoryList.ItemsSource = null;
        ShowMoreHistoryButton.IsVisible = false;
        _branches = new List<BranchInfo>();
        BranchButtonText.Text = Tr.T("MAIN.NO_BRANCH");
        UpdateWorktreeButton();
        ShowChangesDiff(null, string.Empty);
        ShowCommitDiff(null, string.Empty);
        UnstagedHeader.Text = Tr.T("MAIN.CHANGES");
        StagedHeader.Text = Tr.T("MAIN.STAGED");
        ShowSync(null, null);
        if (_describedStatus != null && StatusText.Text == _describedStatus)
            SetStatus(Tr.T("MAIN.READY"), false);
        _suppressSelection = false;
        UpdateHints();
        UpdateButtons();
    }

    private static string DescribeStatus(RepositoryStatus status)
    {
        string branch = status.IsDetached ? Tr.T("STATUS.DETACHED_HEAD") : status.Branch!;
        string upstream = status.Upstream == null ? Tr.T("STATUS.NOT_PUBLISHED") :
                          status.Ahead == 0 && status.Behind == 0 ? Tr.T("STATUS.UP_TO_DATE",
                                                                         ("upstream", status.Upstream)) :
                          Tr.T("STATUS.AHEAD_BEHIND", ("ahead", status.Ahead), ("behind", status.Behind),
                               ("upstream", status.Upstream));
        return Tr.T("STATUS.ON_BRANCH", ("branch", branch), ("upstream", upstream));
    }

    // Changes

    private async Task OnFileSelectedAsync(ListBox list, ListBox otherList, bool staged)
    {
        if (_suppressSelection || _repository == null)
            return;

        if (list.SelectedItem is not FileChange change)
        {
            if (otherList.SelectedItem == null)
                ShowChangesDiff(null, string.Empty);
            return;
        }

        _suppressSelection = true;
        otherList.SelectedItems?.Clear();
        _suppressSelection = false;

        await ShowFileDiffAsync(change, staged);
    }

    private async Task ShowFileDiffAsync(FileChange change, bool staged)
    {
        if (_repository == null)
            return;

        await ShowSelectedChangeAsync(change, staged);
    }

    private static List<FileChange> Selected(ListBox list)
    {
        return list.SelectedItems?.OfType<FileChange>().ToList() ?? new List<FileChange>();
    }

    private async Task StageSelectedAsync()
    {
        List<FileChange> changes = Selected(UnstagedList);
        if (changes.Count == 0)
            return;

        await RunGitAsync(Tr.T("STATUS.STAGING"),
                          repository => repository.StageAsync(changes.Select(change => change.Path)));
    }

    private async Task UnstageSelectedAsync()
    {
        List<FileChange> changes = Selected(StagedList);
        if (changes.Count == 0)
            return;

        // A rename is unstaged by resetting both its old and new paths
        IEnumerable<string> paths = changes.SelectMany(change =>
            change.OriginalPath == null ? new[] { change.Path } : new[] { change.OriginalPath, change.Path });
        await RunGitAsync(Tr.T("STATUS.UNSTAGING"), repository => repository.UnstageAsync(paths));
    }

    private async Task DiscardSelectedAsync()
    {
        List<FileChange> changes = Selected(UnstagedList);
        if (changes.Count == 0)
        {
            SetStatus(Tr.T("STATUS.SELECT_UNSTAGED_CHANGES_DISCARD"), false);
            return;
        }

        string what = changes.Count == 1 ? changes[0].Path : Tr.Count("STATUS.FILES", changes.Count);
        bool discard = await ConfirmIfAsync(_settings.Prompts.DiscardingChanges, Tr.T("LINES.DISCARD_CHANGES"),
                                            Tr.T("STATUS.DISCARD_FILES_QUESTION", ("what", what)),
                                            Tr.T("COMMON.DISCARD"));
        if (!discard)
            return;

        if (await RunGitAsync(Tr.T("STATUS.DISCARDING"), repository => repository.DiscardAsync(changes),
                              Tr.T("STATUS.DISCARDED")))
            ShowDiscardCopy();
    }

    // "Discarded. A copy is in …": clicking the status opens the folder with the copies
    private void ShowDiscardCopy()
    {
        if (_repository?.LastDiscardBackup is not { } folder)
            return;

        SetStatus(Tr.T("STATUS.DISCARDED_COPY_FILES_KEPT", ("folder", folder)), false);
        _statusFolder = folder;
    }

    private async Task OnAmendToggledAsync()
    {
        if (_repository == null || AmendBox.IsChecked != true || !string.IsNullOrWhiteSpace(SummaryBox.Text))
            return;

        string? message = await _repository.GetLastCommitMessageAsync();
        if (message == null)
            return;

        (string text, List<CoAuthor> coAuthors) = CoAuthor.Extract(message);
        string[] parts = text.Split('\n', 2);
        SummaryBox.Text = parts[0].Trim();
        DescriptionBox.Text = parts.Length > 1 ? parts[1].Trim('\n', '\r') : string.Empty;
        SetCoAuthors(coAuthors);
    }

    private async Task CommitAsync()
    {
        if (_repository == null || _status == null)
            return;

        string summary = SummaryBox.Text?.Trim() ?? string.Empty;
        string description = DescriptionBox.Text?.Trim() ?? string.Empty;
        bool amend = AmendBox.IsChecked == true;

        if (summary.Length == 0)
        {
            SetStatus(Tr.T("STATUS.WRITE_SUMMARY_FIRST"), true);
            SummaryBox.Focus();
            return;
        }

        if (_status.Staged.Count == 0 && !amend)
        {
            SetStatus(Tr.T("STATUS.NOTHING_STAGED_STAGE_CHANGES"), true);
            return;
        }

        if (!await ConfirmLineEndingsAsync() || !await ConfirmWhitespaceAsync())
            return;

        string message = CoAuthor.Append(description.Length == 0 ? summary : summary + "\n\n" + description,
                                         _coAuthors);
        List<CoAuthor> coAuthors = _coAuthors.ToList();
        bool success = await RunGitAsync(Tr.T("STATUS.COMMITTING"),
                                         repository => repository.CommitAsync(message, amend),
                                         amend ? Tr.T("STATUS.AMENDED_LAST_COMMIT") : Tr.T("STATUS.COMMITTED"));
        if (success)
        {
            await RememberCommitAsync(summary, description, coAuthors);
            SummaryBox.Text = string.Empty;
            DescriptionBox.Text = string.Empty;
            AmendBox.IsChecked = false;
            SetCoAuthors(Array.Empty<CoAuthor>());

            // The template prefills the next message again
            _templateRepository = null;
            await LoadTemplateAsync();
        }
    }

    // Branches

    private async Task SwitchToBranchAsync(BranchInfo branch)
    {
        if (_repository == null || branch.IsCurrent)
            return;

        string? leaving = _status?.Branch;
        bool clean = _status is { Staged.Count: 0, Unstaged.Count: 0 };
        BranchSwitchChanges? handled = await HandleChangesBeforeSwitchAsync(branch.Name);
        if (handled == null)
        {
            await RefreshAsync();
            return;
        }

        bool switched;
        string arrived = branch.Name;
        if (!branch.IsRemote)
            switched = await RunGitAsync(Tr.T("STATUS.SWITCHING", ("branch", branch.Name)),
                                         repository => repository.SwitchAsync(branch.Name),
                                         Tr.T("STATUS.SWITCHED", ("branch", branch.Name)));
        else
        {
            // Use an existing local branch with the same name, otherwise create one that tracks the remote
            arrived = branch.Name.Substring(branch.Name.IndexOf('/') + 1);
            string localName = arrived;
            bool localExists = _branches.Any(other => !other.IsRemote && other.Name == localName);
            switched = await RunGitAsync(Tr.T("STATUS.SWITCHING", ("branch", localName)),
                                         repository => localExists ? repository.SwitchAsync(localName)
                                                                   : repository.SwitchToRemoteAsync(branch.Name),
                                         Tr.T("STATUS.SWITCHED", ("branch", localName)));
        }

        // Changes kept with the branch come back when nothing else was brought along to clash with them
        if (switched && (clean || handled != BranchSwitchChanges.Bring))
            await RestoreKeptChangesAsync(arrived, Tr.T("STATUS.SWITCHED_BROUGHT_BACK", ("branch", arrived)));
        else if (!switched && handled == BranchSwitchChanges.KeepWithBranch)
            await RestoreKeptChangesAsync(leaving, Tr.T("STATUS.COULDN_SWITCH_YOUR_CHANGES"));
    }

    // Brings back what was kept with the branch now checked out (or with the one left, if switching failed)
    private async Task RestoreKeptChangesAsync(string? branch, string successText)
    {
        if (_repository == null || branch == null)
            return;

        GitResult? restored = await _repository.RestoreKeptChangesAsync(branch);
        if (restored != null)
            ReportResult(restored, successText);
        await RefreshAsync();
    }

    // Brings changes along, stashes them or keeps them with the branch; null when cancelled or failed
    private async Task<BranchSwitchChanges?> HandleChangesBeforeSwitchAsync(string target)
    {
        BranchSwitchChanges mode = _settings.Prompts.SwitchingWithChanges;
        if (_repository == null || _status == null)
            return BranchSwitchChanges.Bring;

        // Kept changes include untracked files, so they stay with their branch too
        bool keeping = mode == BranchSwitchChanges.KeepWithBranch;
        bool untrackedOnly = _status.Staged.Count == 0 &&
                             _status.Unstaged.All(change => change.Kind == ChangeKind.Untracked);
        if (_status.Staged.Count == 0 && _status.Unstaged.Count == 0)
            return keeping ? BranchSwitchChanges.KeepWithBranch : BranchSwitchChanges.Bring;
        if (untrackedOnly && !keeping)
            return BranchSwitchChanges.Bring;

        string current = _status.Branch ?? Tr.T("BRANCH_PICKER.CURRENT_BRANCH");
        if (mode == BranchSwitchChanges.Ask)
        {
            string bring = Tr.T("STATUS.BRING", ("target", target));
            string leave = Tr.T("STATUS.LEAVE", ("current", current));
            string keep = Tr.T("STATUS.KEEP", ("current", current));
            string? choice = await Dialogs.ChooseAsync(this, Tr.T("STATUS.UNCOMMITTED_CHANGES"),
                                                       Tr.T("STATUS.WHERE_SHOULD_THEY_GO"),
                                                       new[] { bring, leave, keep });
            if (choice == null)
                return null;
            mode = choice == bring ? BranchSwitchChanges.Bring :
                   choice == keep ? BranchSwitchChanges.KeepWithBranch : BranchSwitchChanges.Stash;
        }

        if (mode == BranchSwitchChanges.Bring)
            return mode;

        if (mode == BranchSwitchChanges.KeepWithBranch && _status.Branch != null)
        {
            GitResult kept = await _repository.KeepChangesWithBranchAsync(_status.Branch);
            return ReportResult(kept, Tr.T("STATUS.STAY_WITH", ("current", current))) ? mode : null;
        }

        GitResult stash = await _repository.StashAsync(Tr.T("STATUS.LEFT_ON", ("current", current), ("target", target)),
                                                       false);
        return ReportResult(stash, Tr.T("STATUS.STASHED_ON", ("current", current))) ? BranchSwitchChanges.Stash : null;
    }

    private async Task CreateBranchAsync()
    {
        if (_repository == null)
            return;

        string? name = await Dialogs.PromptAsync(this, Tr.T("STATUS.NEW_BRANCH"),
                                                 Tr.T("STATUS.NEW_BRANCH_NAME"));
        if (name == null)
            return;

        await RunGitAsync(Tr.T("STATUS.CREATING", ("repository", name)),
                          repository => repository.CreateBranchAsync(name, true),
                          Tr.T("STATUS.CREATED_SWITCHED", ("name", name)));
    }

    // given: a branch picked already; the current one is left for the default branch first, as GitHub Desktop does
    private async Task DeleteBranchAsync(string? given = null)
    {
        if (_repository == null)
            return;

        string? name = given;
        if (name == null)
        {
            List<string> candidates = _branches
                .Where(branch => !branch.IsRemote && !branch.IsCurrent).Select(branch => branch.Name).ToList();
            if (candidates.Count == 0)
            {
                SetStatus(Tr.T("STATUS.THERE_NO_OTHER_LOCAL"), false);
                return;
            }

            name = await Dialogs.ChooseAsync(this, Tr.T("STATUS.DELETE_BRANCH"), Tr.T("STATUS.BRANCH_TO_DELETE"),
                                             candidates);
            if (name == null)
                return;
        }

        BranchInfo? branch = _branches.FirstOrDefault(other => !other.IsRemote && other.Name == name);
        string? upstream = branch is { Upstream: not null, IsGone: false } ? branch.Upstream : null;
        bool? alsoRemote = await Dialogs.DeleteBranchAsync(this, name, upstream);
        if (alsoRemote == null)
            return;

        // Git can't delete the branch it's on, so the default branch is checked out first
        if (branch?.IsCurrent == true)
        {
            string main = await _repository.GetDefaultBranchAsync();
            if (main == name)
            {
                SetStatus(Tr.T("STATUS.CANT_DELETE_DEFAULT", ("name", name)), true);
                return;
            }

            if (!await RunGitAsync(Tr.T("STATUS.SWITCHING_TO", ("branch", main)),
                                   repository => repository.SwitchAsync(main)))
                return;
        }

        GitResult result = await _repository.DeleteBranchAsync(name, false);
        if (!result.Success)
        {
            bool force = await Dialogs.ConfirmAsync(this, Tr.T("STATUS.NOT_MERGED"),
                                                    Tr.T("STATUS.NOT_MERGED_QUESTION", ("name", name)),
                                                    Tr.T("STATUS.DELETE_ANYWAY"));
            if (!force)
                return;

            result = await _repository.DeleteBranchAsync(name, true);
        }

        if (result.Success && alsoRemote == true && upstream != null)
            result = await _repository.DeleteRemoteBranchAsync(upstream);
        ReportResult(result, Tr.T("STATUS.DELETED", ("name", name)));
        await RefreshAsync();
    }

    // History

    private async Task OnCommitSelectedAsync()
    {
        if (_suppressSelection || _repository == null)
            return;

        if (await CompareSelectedCommitsAsync())
            return;

        if (HistoryList.SelectedItem is not CommitInfo commit)
        {
            ClearCommitFiles();
            ShowCommitDiff(null, string.Empty);
            return;
        }

        await ShowCommitAsync(commit);
    }

    // Diff views

    private void ShowChangesDiff(string? text, string title)
    {
        // The same diff already on screen isn't rebuilt, so a refresh doesn't make it jump
        if (text != null && text == _changesDiffText && title == DiffTitle.Tag as string && DiffList.IsVisible &&
            DiffList.ItemsSource != null)
            return;

        bool newFile = title != DiffTitle.Tag as string;
        _changesDiffText = text;
        ShowTitle(DiffTitle, title);
        ShowText(ImageView, MarkdownView, DiffList);
        RenderDiff(DiffList, text, newFile);
    }

    private void ShowCommitDiff(string? text, string title)
    {
        bool newFile = title != CommitDiffTitle.Tag as string;
        _commitDiffText = text;
        ShowTitle(CommitDiffTitle, title);
        ShowText(CommitImageView, CommitMarkdownView, CommitDiffList);
        RenderDiff(CommitDiffList, text, newFile);
    }

    // newFile: a file just opened scrolls to its first change, when that's chosen in Options
    private void RenderDiff(ListBox list, string? text, bool newFile = false)
    {
        _ = RenderDiffAsync(list, text, newFile);
    }

    // Which render of each diff list is the latest, so a slower earlier one is dropped when it finishes
    private readonly Dictionary<ListBox, int> _renders = new Dictionary<ListBox, int>();

    private async Task RenderDiffAsync(ListBox list, string? text, bool newFile)
    {
        int render = _renders[list] = _renders.GetValueOrDefault(list) + 1;
        bool commit = list == CommitDiffList;
        DiffOverview marks = commit ? CommitDiffMarks : DiffMarks;
        (commit ? CommitDiffStats : DiffStats).Show(text);
        if (text == null)
        {
            list.ItemsSource = null;
            marks.Show(null);
            UpdateHints();
            return;
        }

        DiffViewMode mode = _settings.DiffView;
        string templateKey = mode switch
        {
            DiffViewMode.Split => "SplitDiffTemplate",
            DiffViewMode.Raw => "RawDiffTemplate",
            _ => "UnifiedDiffTemplate"
        };
        // Parsing and colouring a large diff takes a moment, so it happens away from the interface
        DiffRow.Prepared? prepared = null;
        try
        {
            if (mode != DiffViewMode.Raw)
                prepared = await Task.Run(() => DiffRow.Prepare(text));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A diff that can't be read shows as git wrote it rather than not at all
            mode = DiffViewMode.Raw;
            templateKey = "RawDiffTemplate";
        }

        if (_renders[list] != render)
            return;

        // Cleared first so no row is reused with the previous view's template
        list.ItemsSource = null;
        list.ItemTemplate = Resources[templateKey] as IDataTemplate;
        ApplyDiffLayout(list);
        bool whitespace = _settings.ShowWhitespace;
        List<DiffRow> rows = mode switch
        {
            DiffViewMode.Split => DiffRow.Split(prepared!, whitespace),
            DiffViewMode.Raw => DiffRow.Raw(text),
            _ => DiffRow.Unified(prepared!, whitespace)
        };
        list.ItemsSource = rows;
        marks.Show(rows);
        // Once laid out, the marks learn how tall a row is
        Dispatcher.UIThread.Post(() =>
        {
            if (list.ContainerFromIndex(0) is { Bounds.Height: > 0 } row)
            {
                marks.RowHeight = row.Bounds.Height;
                marks.InvalidateVisual();
            }
        }, DispatcherPriority.Loaded);
        UpdateHints();
        if (newFile && _settings.JumpToFirstChange)
            JumpToFirstChange(list, rows);
    }

    // Rows shown above the first change, so it isn't the very first line on screen
    private const int ROWS_ABOVE_FIRST_CHANGE = 3;

    private static void JumpToFirstChange(ListBox list, List<DiffRow> rows)
    {
        int first = rows.FindIndex(row => row.IsAdded || row.IsRemoved);
        if (first >= 0)
            Dispatcher.UIThread.Post(() => ScrollNearTop(list, first), DispatcherPriority.Loaded);
    }

    // Scrolls so a row is near the top, with a few rows of what comes before above it
    private static void ScrollNearTop(ListBox list, int index)
    {
        if (list.ItemsSource is not IList<DiffRow> rows || index >= rows.Count)
            return;
        // Scrolling to a row a screen further down first, then back up to the row, leaves the row near the top
        int viewportRows = list.Scroll is { } scroll && list.ContainerFromIndex(0) is { Bounds.Height: > 0 } row
            ? (int)(scroll.Viewport.Height / row.Bounds.Height)
            : 0;
        int top = Math.Max(0, index - ROWS_ABOVE_FIRST_CHANGE);
        list.ScrollIntoView(Math.Min(rows.Count - 1, top + Math.Max(0, viewportRows - 1)));
        list.ScrollIntoView(top);
    }

    private void OnDiffModeChanged(ComboBox source)
    {
        if (_updatingDiffMode || source.SelectedIndex < 0)
            return;

        _settings.DiffView = (DiffViewMode)source.SelectedIndex;
        _settings.Save();

        // Both selectors show the same setting
        _updatingDiffMode = true;
        DiffModeBox.SelectedIndex = source.SelectedIndex;
        CommitDiffModeBox.SelectedIndex = source.SelectedIndex;
        _updatingDiffMode = false;
        UpdateDiffOptionsState();

        RenderDiff(DiffList, _changesDiffText);
        RenderDiff(CommitDiffList, _commitDiffText);
    }

    // Running commands

    private async Task<bool> RunGitAsync(string busyText, Func<GitRepository, Task<GitResult>> action,
                                         string? successText = null)
    {
        if (_repository == null || _busy)
            return false;

        bool success = false;
        SetBusy(true, busyText);
        try
        {
            GitResult result = await action(_repository);
            _lastGitResult = result;
            success = ReportResult(result, successText);
            await NoteRemoteAsync(_repository.Path, result, false);
        }
        catch (Exception exception) when (exception is GitException or IOException or UnauthorizedAccessException)
        {
            SetStatus(FirstLine(exception.Message), true);
        }
        finally
        {
            SetBusy(false, null);
        }

        await RefreshAsync();
        return success;
    }

    private const int FORK_PUSH_ATTEMPTS = 4;
    private static readonly TimeSpan ForkPushWait = TimeSpan.FromSeconds(3);

    // The answer to the last command run through RunGitAsync, for steps that look at more than success
    private GitResult? _lastGitResult;

    private bool ReportResult(GitResult result, string? successText)
    {
        if (result.Success)
        {
            SetStatus(successText ?? Tr.T("STATUS.DONE"), false);
            return true;
        }

        // GitHub says the same for a deleted repository and for one this account can't see
        if (MissingRemote.UrlIn(result.Message) is { } missing)
        {
            SetStatus(Tr.T("STATUS.DELETED_OR_UNREACHABLE", ("remote", missing)), true);
            _ = ShowGitErrorAsync(Tr.T("STATUS.DELETED_OR_UNREACHABLE_LONG", ("remote", missing),
                                       ("details", result.Message)));
            return false;
        }

        SetStatus(Tr.T("STATUS.SEE_GIT_LOG", ("message", FirstLine(result.Message))), true);
        if (PushRefusal.Parse(result.Message) is { } refusal)
            _ = ExplainPushRefusalAsync(refusal);
        else
            _ = ShowGitErrorAsync(result.Message);
        return false;
    }

    // Like GitHub Desktop, a failed command opens a window so the error isn't missed; Options can turn it off
    private async Task ShowGitErrorAsync(string message)
    {
        // One window at a time: a burst of failures shows the first; the status bar and Git log have the rest
        if (!_settings.Prompts.ShowingGitErrors || message.Trim().Length == 0 || _showingGitError)
            return;

        string[] lines = message.Trim().Split('\n');
        string shown = string.Join("\n", lines.Take(MAX_ERROR_LINES)) +
                       (lines.Length > MAX_ERROR_LINES ? Tr.T("STATUS.REST_IN_LOG") : string.Empty);
        _showingGitError = true;
        bool openLog;
        try
        {
            openLog = await Dialogs.GitErrorAsync(this, shown);
        }
        finally
        {
            _showingGitError = false;
        }

        if (!openLog)
            return;

        LogToggle.IsChecked = true;
        LogBox.IsVisible = true;
        ScrollLogToEnd();
    }

    // GitHub said no: usually an organisation that hasn't approved Urras yet, or no write access
    private async Task ExplainPushRefusalAsync(PushRefusal refusal)
    {
        // Without write access the way on is a fork, as GitHub Desktop offers
        if (await CanForkInsteadAsync(refusal) is { } client)
        {
            int choice = await Dialogs.PickActionAsync(
                this, Tr.T("STATUS.PUSH_REFUSED"),
                Tr.T("STATUS.FORK_INSTEAD", ("user", refusal.User), ("repository", refusal.Repository)),
                null, Tr.T("STATUS.FORK_AND_PUSH"), Tr.T("STATUS.OPEN_GITHUB_PAGE"));
            if (choice == 0)
                await ForkAndPushAsync(client, refusal);
            else if (choice == 1)
                OpenGitHubAppPage();
            return;
        }

        string message = Tr.T("STATUS.PUSH_REFUSED_TEXT", ("user", refusal.User), ("repository", refusal.Repository),
                              ("owner", refusal.Owner));
        if (await Dialogs.ConfirmAsync(this, Tr.T("STATUS.PUSH_REFUSED"), message, Tr.T("STATUS.OPEN_GITHUB_PAGE")))
            OpenGitHubAppPage();
    }

    private void OpenGitHubAppPage()
    {
        string? problem = SystemShell.OpenUrl(GITHUB_APP_PAGE + DeviceSignIn.GITHUB_CLIENT_ID);
        if (problem != null)
            SetStatus(problem, true);
    }

    // The signed-in GitHub account, when it plainly has no write access to the refused repository
    private async Task<PlatformClient?> CanForkInsteadAsync(PushRefusal refusal)
    {
        if (_repository == null || _accounts == null || RemoteIdentity.Read(_repository.Path) is not { } origin ||
            !string.Equals(origin.Owner + "/" + origin.Name, refusal.Repository, StringComparison.OrdinalIgnoreCase) ||
            await _accounts.ClientForHostAsync(origin.Host) is not GitHubClient client)
            return null;
        PlatformAccess? access = await AccessAsync(client, origin);
        return access is { CanPush: false } ? client : null;
    }

    private async Task ForkAndPushAsync(PlatformClient client, PushRefusal refusal)
    {
        if (_repository is not { } repository || RemoteIdentity.Read(repository.Path) is not { } original)
            return;

        SetBusy(true, Tr.T("STATUS.FORKING", ("repository", refusal.Repository)));
        try
        {
            PlatformRepository fork = await PlatformClient.SafelyAsync(() =>
                                                                           client.ForkAsync(original.Owner,
                                                                                            original.Name));
            string originalUrl = RemoteIdentity.OriginUrl(repository.Path) ?? original.WebUrl + ".git";
            List<string> remotes = await repository.GetRemotesAsync();
            GitResult upstream = remotes.Contains(ForkSettings.UPSTREAM)
                ? await repository.SetRemoteUrlAsync(ForkSettings.UPSTREAM, originalUrl)
                : await repository.AddRemoteAsync(ForkSettings.UPSTREAM, originalUrl);
            GitResult origin = upstream.Success
                ? await repository.SetRemoteUrlAsync(RemoteIdentity.ORIGIN, fork.CloneUrl)
                : upstream;
            if (!ReportResult(origin, null))
                return;
            await repository.SaveForkSettingsAsync(original, ForkTarget.Parent);

            // A fresh fork can take a moment before it takes pushes
            SetBusy(true, Tr.T("STATUS.PUSHING_TO", ("repository", fork.FullName)));
            GitResult pushed = await repository.PushToAsync(RemoteIdentity.ORIGIN);
            for (int attempt = 1; !pushed.Success && attempt < FORK_PUSH_ATTEMPTS; attempt++)
            {
                await Task.Delay(ForkPushWait);
                pushed = await repository.PushToAsync(RemoteIdentity.ORIGIN);
            }

            ReportResult(pushed, Tr.T("STATUS.FORKED_AND_PUSHED", ("fork", fork.FullName),
                                      ("repository", refusal.Repository)));
        }
        catch (PlatformException exception)
        {
            SetStatus(Tr.T("STATUS.COULDNT_FORK", ("repository", refusal.Repository), ("error", exception.Message)),
                      true);
        }
        finally
        {
            SetBusy(false, null);
        }

        _forkAccess.Remove(repository.Path);
        await UpdateForkSafelyAsync(repository.Path, false, true);
        await RefreshAsync();
    }

    // Called off the interface thread with Git's progress: "Cloning game (2 of 5)…  48%" in the status line
    private Action<string> CloneStatus(string text)
    {
        return line =>
        {
            if (GitProgress.Parse(line) is not { } progress || CloneProgress.Overall(progress) is not { } overall)
                return;
            Dispatcher.UIThread.Post(() =>
            {
                if (_busy)
                    StatusText.Text = text + "  " + (int)overall + "%";
            });
        };
    }

    private void SetBusy(bool busy, string? text)
    {
        _busy = busy;
        if (text != null)
            SetStatus(text, false);
        UpdateButtons();
        Cursor = busy ? new Cursor(StandardCursorType.Wait) : Cursor.Default;
    }

    private void SetStatus(string text, bool isError)
    {
        StatusText.Text = text;
        StatusText.Foreground = isError ? ErrorBrush : NormalBrush;
        _statusRepository = _repository?.Path;
        _statusFolder = null;
        StatusText.Cursor = null;
        ToolTip.SetTip(StatusText, null);
    }

    private void UpdateButtons()
    {
        bool ready = _repository != null && !_busy;
        foreach (Control control in new Control[]
                 {
                     SyncButton, SyncMenuButton, RefreshButton, WorktreeButton, BranchButton, BranchMenuButton,
                     StashMenuButton, StageAllButton, UnstageAllButton, StageSelectedButton, UnstageSelectedButton,
                     DiscardButton, CommitButton
                 })
        {
            control.IsEnabled = ready;
        }

        AddRepositoryButton.IsEnabled = !_busy;
        CloneButton.IsEnabled = !_busy;
        NewGroupButton.IsEnabled = !_busy;
        RemoveRepositoryButton.IsEnabled = !_busy;
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            e.Handled = true;
            _ = RefreshAsync();
        }
        else if (e.Key == Key.F1)
        {
            e.Handled = true;
            _ = Dialogs.ShortcutsAsync(this);
        }
        else if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control) &&
                 !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            e.Handled = true;
            RepositorySearchBox.Focus();
            RepositorySearchBox.SelectAll();
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && FileShortcut(e) is { } action)
        {
            e.Handled = true;
            _ = action();
        }
        else if (e.Key == Key.R && e.KeyModifiers == KeyModifiers.Control && _repository != null)
        {
            e.Handled = true;
            _ = OpenNewPullRequestAsync();
        }
        else if (e.Key == Key.Tab && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            _ = StepTabAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
        }
        else if (e.Key == Key.W && e.KeyModifiers == KeyModifiers.Control && _tabs.Paths.Count > 1)
        {
            e.Handled = true;
            _ = CloseTabAsync(_tabs.Active);
        }
        else if (e.Key == Key.B && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            _ = OpenBranchPickerAsync();
        }
        else if (e.Key == Key.P && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            _ = ShowQuickLaunchAsync();
        }
        else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control) &&
                 (SummaryBox.IsFocused || DescriptionBox.IsFocused))
        {
            e.Handled = true;
            _ = CommitAsync();
        }
    }

    // Ctrl+N, Ctrl+O, Ctrl+Shift+O and Ctrl+, as in GitHub Desktop
    private Func<Task>? FileShortcut(KeyEventArgs e)
    {
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        return e.Key switch
        {
            Key.N when !shift => NewRepositoryAsync,
            Key.O when shift => CloneRepositoryAsync,
            Key.O => AddRepositoryAsync,
            Key.OemComma => () => OpenOptionsAsync(OptionsWindow.AccountsSection),
            _ => null
        };
    }

    private void OnGitCommandFinished(string commandLine, GitResult result, bool quiet)
    {
        // Reads that worked are left out; a read that failed is worth seeing, but not a config key that isn't set
        if ((result.Success && (quiet || GitCommandKind.IsReading(commandLine))) ||
            GitCommandKind.IsUnsetConfigRead(commandLine, result.ExitCode))
            return;

        Dispatcher.UIThread.Post(() => AppendLog(commandLine, result));
    }

    private void AppendLog(string commandLine, GitResult result)
    {
        // Progress lines end in a lone carriage return, which would hide them in the box
        result = new GitResult(result.ExitCode, NormaliseLineBreaks(result.Output), NormaliseLineBreaks(result.Error));
        _log.Append("> ").Append(commandLine).Append(result.Success ? string.Empty : $"   [exit {result.ExitCode}]")
            .AppendLine();
        string details = (result.Output + result.Error).Trim();
        if (details.Length > 0)
            _log.AppendLine(details);

        if (_log.Length > MAX_LOG_CHARACTERS)
            _log.Remove(0, _log.Length - MAX_LOG_CHARACTERS);

        LogBox.Text = _log.ToString();
        if (LogBox.IsVisible)
            ScrollLogToEnd();
    }

    // Scrolled after the box has its size, or a box that was hidden shows an empty stretch
    private void ScrollLogToEnd()
    {
        Dispatcher.UIThread.Post(() => LogBox.CaretIndex = LogBox.Text?.Length ?? 0, DispatcherPriority.Background);
    }

    private static string NormaliseLineBreaks(string text)
    {
        return text.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    private static string FirstLine(string text)
    {
        string trimmed = text.Trim();
        int newline = trimmed.IndexOf('\n');
        return newline < 0 ? trimmed : trimmed.Substring(0, newline).Trim();
    }
}
