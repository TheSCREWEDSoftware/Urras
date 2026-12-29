using Avalonia.Controls;
using Avalonia.Input;
using Urras.Core.Git;
using Urras.Core.Localization;

namespace Urras.App;

// Searching the history, file history, blame, files at a commit, comparing revisions and the reflog
public partial class MainWindow
{
    private const int HISTORY_TAB = 1;

    private HistoryFilter? _historyFilter;

    // Opens the profile or commit under the pointer; a picture is inside its row, so the person is found first
    private void OpenLinkUnder(Control host, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(host).Properties.IsLeftButtonPressed)
            return;

        CommitPerson? person = null;
        for (Control? control = e.Source as Control; control != null && control != host;
             control = control.Parent as Control)
        {
            if (control is { Tag: "parent", DataContext: ParentLink parent })
            {
                e.Handled = true;
                ShowCommitInHistory(parent.Hash);
                return;
            }

            if (control is { Tag: "person", DataContext: CommitPerson picked })
                person = picked;
            if (control.Tag is not string link || control.DataContext is not CommitInfo commit || commit.IsStash)
                continue;

            string? url = link != "author" ? CommitUrl(commit.Hash)
                        : person != null ? PersonUrl(person, commit) : AuthorUrl(commit);
            if (url == null)
                return;
            e.Handled = true;
            _ = Report(SystemShell.OpenUrl(url));
            return;
        }
    }

    // Selects a commit in the history and scrolls to it; one not loaded yet is named in the status line
    private void ShowCommitInHistory(string hash)
    {
        if (HistoryList.ItemsSource is not IEnumerable<CommitInfo> commits ||
            commits.FirstOrDefault(commit => commit.Hash == hash) is not { } found)
        {
            SetStatus(Tr.T("HISTORY.NOT_LOADED", ("hash", Hashes.Short(hash))), false);
            return;
        }

        HistoryList.SelectedItem = found;
        HistoryList.ScrollIntoView(found);
    }

    private void InitializeHistoryTools()
    {
        // A click on an author's name or picture, or on a commit's hash, opens it on the website instead of selecting
        HistoryList.AddHandler(PointerPressedEvent, (_, e) => OpenLinkUnder(HistoryList, e),
                               Avalonia.Interactivity.RoutingStrategies.Tunnel);
        CommitDetails.AddHandler(PointerPressedEvent, (_, e) => OpenLinkUnder(CommitDetails, e),
                                 Avalonia.Interactivity.RoutingStrategies.Tunnel);
        CopyCommitHashButton.Click += async (_, _) =>
        {
            if (CommitDetails.DataContext is CommitInfo shown)
                await CopyAsync(shown.Hash);
        };
        CommitBodyToggle.IsCheckedChanged += (_, _) => FoldCommitBody();


        SearchModeBox.SelectedIndex = 0;
        SearchBox.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;

            e.Handled = true;
            await SearchHistoryAsync();
        };
        ClearSearchButton.Click += async (_, _) => await ClearHistorySearchAsync();
        // Emptying the box, with its clear button or by deleting the text, shows the whole history again
        SearchBox.TextChanged += async (_, _) =>
        {
            if (_historyFilter != null && string.IsNullOrWhiteSpace(SearchBox.Text))
                await ClearHistorySearchAsync();
        };
        AllBranchesBox.IsChecked = _settings.HistoryAllBranches;
        AllBranchesBox.Click += async (_, _) =>
        {
            _settings.HistoryAllBranches = AllBranchesBox.IsChecked == true;
            _settings.Save();
            await RefreshAsync();
        };
        CommitFilesList.ContextMenu = CommitFileContextMenu();
        UpdateSearchState();
    }

    // Search

    private async Task SearchHistoryAsync()
    {
        string text = SearchBox.Text?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            await ClearHistorySearchAsync();
            return;
        }

        _historyFilter = new HistoryFilter((HistorySearch)Math.Max(0, SearchModeBox.SelectedIndex), text);
        UpdateSearchState();
        ClearCommitFiles();
        ShowCommitDiff(null, string.Empty);
        await RefreshAsync();
    }

    private async Task ClearHistorySearchAsync()
    {
        _historyFilter = null;
        SearchBox.Text = string.Empty;
        UpdateSearchState();
        await RefreshAsync();
    }

    private void UpdateSearchState()
    {
        ClearSearchButton.IsVisible = _historyFilter != null;
        HistoryFilterText.Text = _historyFilter == null ? string.Empty
                                                        : _historyFilter.Description + " · " +
                                                              Tr.Count("NO_CHANGES.COMMITS", _history.Count);
        HistoryHint.Text = _historyFilter == null ? Tr.T("MAIN.NO_COMMITS") : Tr.T("HISTORY.NO_COMMITS_MATCH_SEARCH");
    }

    private async Task ShowFileHistoryAsync(string path)
    {
        MainTabs.SelectedIndex = HISTORY_TAB;
        SearchModeBox.SelectedIndex = (int)HistorySearch.Path;
        SearchBox.Text = path;
        await SearchHistoryAsync();
    }

    // Two selected commits are compared, older to newer
    private async Task<bool> CompareSelectedCommitsAsync()
    {
        List<CommitInfo> selected = HistoryList.SelectedItems?.OfType<CommitInfo>().ToList() ?? new List<CommitInfo>();
        if (selected.Count != 2)
            return false;

        List<CommitInfo> ordered = selected.OrderByDescending(commit => _history.IndexOf(commit)).ToList();
        await ShowSourceAsync(new DiffSource(Tr.T("HISTORY.COMPARE_TWO", ("from", ordered[0].ShortHash),
                                                  ("to", ordered[1].ShortHash)),
                                             ordered[1].Hash, ordered[0].Hash));
        return true;
    }

    private async Task CompareWithBranchAsync()
    {
        if (_repository == null)
            return;

        string? branch = await Dialogs.ChooseAsync(this, Tr.T("HISTORY.COMPARE"), Tr.T("HISTORY.COMPARE_WITH"),
                                                    OtherBranchNames());
        if (branch == null)
            return;

        MainTabs.SelectedIndex = HISTORY_TAB;
        await ShowSourceAsync(new DiffSource(Tr.T("HISTORY.COMPARE_HEAD", ("branch", branch)), branch, "HEAD"));
    }

    // Blame and file views

    private async Task ShowBlameAsync(string path, string? revision)
    {
        if (_repository == null)
            return;

        try
        {
            List<BlameLine> lines = await _repository.GetBlameAsync(path, revision);
            string at = revision == null ? Tr.T("HISTORY.WORKING_COPY") : Hashes.Short(revision);
            BlameWindow window = new BlameWindow(Tr.T("HISTORY.BLAME", ("path", path), ("at", at)), path,
                                                 lines);
            window.CommitRequested += async hash => await ShowCommitByHashAsync(hash);
            window.Show(this);
        }
        catch (GitException exception)
        {
            SetStatus(Tr.T("HISTORY.BLAME_2", ("path", path), ("exception", FirstLine(exception.Message))), true);
        }
    }

    private async Task ShowCommitByHashAsync(string hash)
    {
        MainTabs.SelectedIndex = HISTORY_TAB;
        CommitInfo? loaded = _history.FirstOrDefault(commit => commit.Hash == hash);
        if (loaded != null)
        {
            HistoryList.SelectedItem = loaded;
            return;
        }

        // Older than the loaded history: shown without selecting a row
        string shortHash = Hashes.Short(hash);
        await ShowSourceAsync(new DiffSource(shortHash, hash, null));
    }

    private async Task ViewFileAsync(string revision, string path)
    {
        if (_repository == null)
            return;

        byte[]? contents = await _repository.GetBlobAsync(revision, path);
        string at = Hashes.Short(revision);
        new FileViewWindow(path + " (" + at + ")", path, contents).Show(this);
    }

    private async Task BrowseFilesAsync(CommitInfo commit)
    {
        if (_repository == null)
            return;

        List<string> files = await _repository.GetTreeFilesAsync(commit.Hash);
        string? file = await Dialogs.ChooseAsync(this, Tr.T("HISTORY.FILES_AT", ("commit", commit.ShortHash)),
                                                  Tr.Count("HISTORY.FILES_AT_COMMIT", files.Count,
                                                           ("commit", commit.ShortHash), ("subject", commit.Subject)),
                                                  files);
        if (file != null)
            await ViewFileAsync(commit.Hash, file);
    }

    // Reflog

    private async Task ShowReflogAsync()
    {
        if (_repository == null)
            return;

        List<ReflogEntry> entries = await _repository.GetReflogAsync();
        (ReflogEntry? entry, string? action) = await Dialogs.ListActionsAsync(
            this, Tr.T("HISTORY.REFLOG"),
            Tr.T("HISTORY.REFLOG_HELP"),
            entries, "ACTION.SHOW_CHANGES", "ACTION.CREATE_BRANCH_HERE", "ACTION.CHECK_OUT");
        if (entry == null || action == null)
            return;

        switch (action)
        {
            case "ACTION.SHOW_CHANGES":
            {
                MainTabs.SelectedIndex = HISTORY_TAB;
                await ShowSourceAsync(new DiffSource(entry.ShortHash + "  " + entry.Action, entry.Hash, null));
                break;
            }
            case "ACTION.CREATE_BRANCH_HERE":
            {
                string? name = await Dialogs.PromptAsync(this, Tr.T("HISTORY.CREATE_BRANCH"),
                                                         Tr.T("HISTORY.NEW_BRANCH_AT", ("commit", entry.ShortHash)));
                if (name != null)
                    await RunGitAsync(Tr.T("STATUS.CREATING", ("repository", name)),
                                      repository => repository.CreateBranchAtAsync(name, entry.Hash),
                                      Tr.T("HISTORY.CREATED_AT", ("name", name), ("commit", entry.ShortHash)));
                break;
            }
            case "ACTION.CHECK_OUT":
                await RunGitAsync(Tr.T("STATUS.CHECKING_OUT", ("branch", entry.ShortHash)),
                                  repository => repository.CheckoutCommitAsync(entry.Hash),
                                  Tr.T("STATUS.CHECKED_OUT", ("branch", entry.ShortHash)));
                break;
            default:
                break;
        }
    }

    // Menus

    // History and blame items for a file in the change lists
    private void AddFileHistoryItems(ContextMenu menu, FileChange change)
    {
        AddMenuItem(menu, Tr.T("HISTORY.FILE_HISTORY"), () => ShowFileHistoryAsync(change.Path));
        if (change.Kind != ChangeKind.Untracked && change.Kind != ChangeKind.Deleted &&
            change.Kind != ChangeKind.Added)
            AddMenuItem(menu, Tr.T("HISTORY.BLAME_3"), () => ShowBlameAsync(change.Path, null));
        menu.Items.Add(new Separator());
    }

    private ContextMenu CommitFileContextMenu()
    {
        ContextMenu menu = new ContextMenu();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (_shownSource == null || CommitFilesList.SelectedItem is not FileChange file)
                return;

            string target = _shownSource.Target;
            AddMenuItem(menu, Tr.T("HISTORY.FILE_HISTORY"), () => ShowFileHistoryAsync(file.Path));
            if (file.Kind != ChangeKind.Deleted)
            {
                AddMenuItem(menu, Tr.T("HISTORY.BLAME_REVISION"), () => ShowBlameAsync(file.Path, target));
                AddMenuItem(menu, Tr.T("HISTORY.VIEW_FILE_REVISION"), () => ViewFileAsync(target, file.Path));
            }

            // The file as it is now on disk, when it still exists there
            string fullPath = Path.Combine(_repository?.Path ?? string.Empty, file.Path);
            if (_repository != null && File.Exists(fullPath))
            {
                menu.Items.Add(new Separator());
                AddLocalFileItems(menu, fullPath);
            }

            menu.Items.Add(new Separator());
            AddMenuItem(menu, Tr.T("HISTORY.COPY_RELATIVE_PATH"), () => CopyAsync(file.Path));
            if (_repository != null)
                AddMenuItem(menu, Tr.T("HISTORY.COPY_FULL_PATH"), () => CopyAsync(fullPath));
            AddViewFileOnlineItem(menu, file.Path, LastRevision(target));
        };
        return menu;
    }

    // A comparison shows as "a..b"; the file is looked at in the later one
    private static string LastRevision(string target)
    {
        int range = target.LastIndexOf("..", StringComparison.Ordinal);
        return range >= 0 ? target[(range + 2)..] : target;
    }

    private void AddHistoryBrowseItems(ContextMenu menu, CommitInfo commit)
    {
        AddMenuItem(menu, Tr.T("HISTORY.BROWSE_FILES_COMMIT"), () => BrowseFilesAsync(commit));
        if ((HistoryList.SelectedItems?.Count ?? 0) == 2)
            AddMenuItem(menu, Tr.T("HISTORY.COMPARE_TWO_SELECTED_COMMITS"),
                        async () => await CompareSelectedCommitsAsync());
    }
}
