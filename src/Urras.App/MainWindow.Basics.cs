using System.Reflection;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// Everyday helpers: hints, file filter, commit message tools, open and copy menus, background fetch
public partial class MainWindow
{
    private const int RECOMMENDED_SUMMARY_LENGTH = 50;
    private const int MAXIMUM_SUMMARY_LENGTH = 72;
    private const int RECENT_MESSAGE_COUNT = 15;
    private const int MAX_WARNINGS_LISTED = 5;
    private const int AUTO_FETCH_START_DELAY_MS = 5000;

    private static IBrush WarningBrush => ThemeBrushes.Warning;

    private readonly DispatcherTimer _autoFetchTimer = new DispatcherTimer();
    private List<CommitInfo> _history = new List<CommitInfo>();
    private CommitTemplate? _template;
    private string? _templateRepository;
    private bool _autoFetching;

    // The folder an error message points to; clicking the status line opens it
    private string? _statusFolder;

    private void InitializeBasics()
    {
        StatusText.PointerPressed += (_, _) =>
        {
            if (_statusFolder != null)
                _ = Report(SystemShell.OpenFolder(_statusFolder));
        };

        HideUntrackedBox.IsChecked = _settings.HideUntracked;
        HideUntrackedBox.Click += (_, _) =>
        {
            _settings.HideUntracked = HideUntrackedBox.IsChecked == true;
            _settings.Save();
            ShowFileLists();
        };
        FileFilterBox.TextChanged += (_, _) => ShowFileLists();

        SummaryBox.TextChanged += (_, _) => UpdateSubjectCounter();
        RecentButton.Click += (_, _) => ShowRecentMessages();
        TemplateButton.Click += async (_, _) =>
        {
            if (_template != null)
                await Dialogs.ShowTextAsync(this, Tr.T("BASICS.COMMIT_MESSAGE_TEMPLATE"), TemplateText(_template));
        };

        AboutButton.Click += async (_, _) => await Dialogs.AboutAsync(this, AppVersion());
        SettingsButton.Click += async (_, _) => await OpenSettingsAsync();

        UnstagedList.ContextMenu = FileContextMenu(UnstagedList);
        StagedList.ContextMenu = FileContextMenu(StagedList);
        HistoryList.ContextMenu = HistoryContextMenu();

        _autoFetchTimer.Tick += async (_, _) => await AutoFetchAsync();
        RestartAutoFetch();
        _ = FetchSoonAfterStartAsync();

        UpdateSubjectCounter();
    }

    // Change lists, filter and line endings

    private async Task ApplyLineEndingWarningsAsync(RepositoryStatus status)
    {
        if (_repository == null)
            return;

        List<string> paths = status.Staged.Concat(status.Unstaged)
            .Where(change => change.Kind != ChangeKind.Deleted)
            .Select(change => change.Path)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Dictionary<string, LineEndingInfo> endings = await LineEndings.GetAsync(_repository.Path, paths);

        foreach (FileChange change in status.Staged)
            change.Warning = endings.GetValueOrDefault(change.Path)?.StagedWarning;
        foreach (FileChange change in status.Unstaged)
            change.Warning = endings.GetValueOrDefault(change.Path)?.WorkingTreeWarning;
    }

    // Shows the current status through the filter box and the untracked files setting
    private void ShowFileLists()
    {
        if (_status == null)
        {
            UnstagedList.ItemsSource = null;
            StagedList.ItemsSource = null;
            UpdateHints();
            return;
        }

        string? selectedUnstaged = (UnstagedList.SelectedItem as FileChange)?.Path;
        string? selectedStaged = (StagedList.SelectedItem as FileChange)?.Path;
        string filter = FileFilterBox.Text?.Trim() ?? string.Empty;

        bool Matches(FileChange change) =>
            filter.Length == 0 || change.DisplayPath.Contains(filter, StringComparison.OrdinalIgnoreCase);

        List<FileChange> unstaged = _status.Unstaged
            .Where(change => !_settings.HideUntracked || change.Kind != ChangeKind.Untracked)
            .Where(Matches)
            .ToList();
        List<FileChange> staged = _status.Staged.Where(Matches).ToList();

        // Unchanged lists are left alone, keeping their scroll position and selection
        string signature = FilesSignature(unstaged) + "\0" + FilesSignature(staged);
        if (signature != _filesSignature || UnstagedList.ItemsSource == null)
        {
            _filesSignature = signature;
            bool wasSuppressed = _suppressSelection;
            _suppressSelection = true;
            UnstagedList.ItemsSource = unstaged;
            StagedList.ItemsSource = staged;
            UnstagedList.SelectedItem = unstaged.FirstOrDefault(change => change.Path == selectedUnstaged);
            StagedList.SelectedItem = staged.FirstOrDefault(change => change.Path == selectedStaged);
            _suppressSelection = wasSuppressed;
        }

        int hidden = _status.Unstaged.Count - unstaged.Count;
        UnstagedHeader.Text = hidden > 0 ? Tr.T("BASICS.CHANGES_HIDDEN", ("count", unstaged.Count), ("hidden", hidden))
                                         : Tr.T("BASICS.CHANGES_COUNTED", ("count", unstaged.Count));
        StagedHeader.Text = staged.Count < _status.Staged.Count ? Tr.T("BASICS.STAGED_OF", ("staged", staged.Count),
                                                                       ("total", _status.Staged.Count))
                                                                : Tr.T("BASICS.STAGED_COUNTED",
                                                                       ("count", staged.Count));
        UpdateHints();
    }

    private string? _filesSignature;
    private string? _historySignature;

    // A new repository starts with fresh lists
    private void ResetListSignatures()
    {
        _filesSignature = null;
        _historySignature = null;
    }

    private static string FilesSignature(IEnumerable<FileChange> changes)
    {
        return string.Join("\n", changes.Select(change => change.Kind + "\t" + change.Path + "\t" +
                                                          change.OriginalPath));
    }

    // Commits, their labels (branches, tags) and stashes; a change in any of them redraws the history
    private static string HistorySignature(IEnumerable<CommitInfo> history)
    {
        // The date format is part of it, so rows show a format chosen in Options straight away
        string format = DisplayFormats.DateFormat + DisplayFormats.TimeFormat + "\n";
        return format + string.Join("\n", history.Select(commit => commit.Hash + "\t" + commit.Refs + "\t" +
                                                                   commit.Stash?.Reference + "\t" +
                                                                   commit.IsUnpushed + commit.IsLocalOnly));
    }

    private void UpdateHints()
    {
        bool hasRepository = _repository != null;
        RepositoryHint.IsVisible = _settings.Repositories.Count == 0 || (_searching && _rootNodes.Count == 0);
        RepositoryHint.Text = _settings.Repositories.Count == 0 ? Tr.T("MAIN.ADD_REPOSITORY_ADD_CLONE")
                                                                : Tr.T("BASICS.NO_REPOSITORIES_MATCH_SEARCH");
        UnstagedHint.IsVisible = hasRepository && UnstagedList.ItemCount == 0;
        bool filtered = _status != null && _status.Unstaged.Count > 0;
        UnstagedHint.Text = filtered ? Tr.T("BASICS.NO_CHANGES_MATCH_FILTER") : Tr.T("MAIN.NO_CHANGES");
        StagedHint.IsVisible = hasRepository && StagedList.ItemCount == 0;
        HistoryHint.IsVisible = hasRepository && HistoryList.ItemCount == 0;
        DiffHint.IsVisible =
            hasRepository && DiffList.ItemCount == 0 && !ImageView.IsVisible && !MarkdownView.IsVisible;
        UpdateNoChanges();
        CommitDiffHint.IsVisible = hasRepository && HistoryList.ItemCount > 0 && CommitDiffList.ItemCount == 0 &&
                                   !CommitImageView.IsVisible && !CommitMarkdownView.IsVisible;
    }

    private Task<GitResult> StageAllOrTrackedAsync(GitRepository repository)
    {
        return _settings.HideUntracked ? repository.StageTrackedAsync() : repository.StageAllAsync();
    }

    // Asks before committing files whose line endings would go in wrong; false cancels the commit
    private async Task<bool> ConfirmLineEndingsAsync()
    {
        if (_status == null)
            return true;

        List<FileChange> problems = _status.Staged.Where(change => change.HasWarning).ToList();
        if (problems.Count == 0)
            return true;

        string list = string.Join("\n", problems.Take(MAX_WARNINGS_LISTED)
                                               .Select(change => "• " + change.Path + ": " + change.Warning));
        if (problems.Count > MAX_WARNINGS_LISTED)
            list += "\n• " + Tr.T("LINE_ENDINGS.AND_MORE", ("count", problems.Count - MAX_WARNINGS_LISTED));

        return await Dialogs.ConfirmAsync(this, Tr.T("LINE_ENDINGS.TITLE"),
                                          Tr.Count("LINE_ENDINGS.PROBLEMS", problems.Count) + "\n\n" + list +
                                              "\n\n" + Tr.T("LINE_ENDINGS.COMMIT_ANYWAY_QUESTION"),
                                          Tr.T("LINE_ENDINGS.COMMIT_ANYWAY"));
    }

    // Commit message helpers

    private void UpdateSubjectCounter()
    {
        int length = SummaryBox.Text?.Length ?? 0;
        SubjectCounter.Text = length.ToString();
        SubjectCounter.Foreground = length > MAXIMUM_SUMMARY_LENGTH ? ErrorBrush :
                                    length > RECOMMENDED_SUMMARY_LENGTH ? WarningBrush : NormalBrush;
    }

    private void ShowRecentMessages()
    {
        if (_repository == null)
            return;

        ContextMenu menu = new ContextMenu();
        foreach (CommitInfo commit in _history.DistinctBy(commit => commit.Subject).Take(RECENT_MESSAGE_COUNT))
        {
            MenuItem item = new MenuItem { Header = Literal(commit.Subject) };
            item.Click += async (_, _) => await UseMessageOfAsync(commit.Hash);
            menu.Items.Add(item);
        }

        if (menu.Items.Count == 0)
        {
            SetStatus(Tr.T("BASICS.NO_COMMITS_YET"), false);
            return;
        }

        menu.Open(RecentButton);
    }

    private async Task UseMessageOfAsync(string hash)
    {
        if (_repository == null)
            return;

        string? message = await _repository.GetCommitMessageAsync(hash);
        if (message != null)
            FillMessage(message);
    }

    private void FillMessage(string message)
    {
        string[] parts = message.Replace("\r\n", "\n").Split('\n', 2);
        SummaryBox.Text = parts[0].Trim();
        DescriptionBox.Text = parts.Length > 1 ? parts[1].Trim('\n') : string.Empty;
    }

    // Loaded once per repository; prefills the message when the template has text besides its guidance
    private async Task LoadTemplateAsync()
    {
        if (_repository == null || _templateRepository == _repository.Path)
            return;

        _templateRepository = _repository.Path;
        string? text = await _repository.GetCommitTemplateAsync();
        _template = text == null ? null : CommitTemplate.Parse(text);

        TemplateButton.IsVisible = _template != null && !_template.IsEmpty;
        ToolTip.SetTip(SummaryBox, _template == null || _template.Guide.Length == 0 ? null : _template.Guide);

        if (_template != null && _template.Message.Length > 0 && string.IsNullOrWhiteSpace(SummaryBox.Text) &&
            string.IsNullOrWhiteSpace(DescriptionBox.Text))
            FillMessage(_template.Message);
    }

    private static string TemplateText(CommitTemplate template)
    {
        string text = template.Guide;
        if (template.Message.Length > 0)
            text += (text.Length > 0 ? "\n\n" : string.Empty) + Tr.T("BASICS.PREFILLED_MESSAGE") + "\n" +
                    template.Message;
        return text;
    }

    // Open and copy menus

    private ContextMenu FileContextMenu(ListBox list)
    {
        ContextMenu menu = new ContextMenu();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (_repository == null || list.SelectedItem is not FileChange change)
                return;

            string fullPath = Path.Combine(_repository.Path, change.Path);
            AddConflictItems(menu, change);
            AddSelectionItems(menu, list);
            AddIgnoreItems(menu, change);
            AddFileHistoryItems(menu, change);
            AddCustomCommandItems(menu, Urras.Core.Commands.CommandScope.File, CurrentContext(file: change.Path));
            if (change.Kind != ChangeKind.Deleted)
            {
                AddLocalFileItems(menu, fullPath);
                menu.Items.Add(new Separator());
            }

            AddMenuItem(menu, Tr.T("HISTORY.COPY_RELATIVE_PATH"), () => CopyAsync(change.Path));
            AddMenuItem(menu, Tr.T("HISTORY.COPY_FULL_PATH"), () => CopyAsync(fullPath));
            // New files aren't on the website yet
            if (change.Kind is not (ChangeKind.Untracked or ChangeKind.Added))
                AddViewFileOnlineItem(menu, change.Path, _status?.Branch ?? "HEAD");
        };
        return menu;
    }

    private ContextMenu HistoryContextMenu()
    {
        ContextMenu menu = new ContextMenu();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (HistoryList.SelectedItem is not CommitInfo commit)
                return;

            if (commit.Stash is { } stash)
            {
                foreach (string action in new[] { "ACTION.APPLY", "ACTION.APPLY_DROP", "ACTION.DROP" })
                    AddMenuItem(menu, Tr.T(action), () => RunStashActionAsync(stash, action));
                return;
            }

            AddMenuItem(menu, Tr.T("BASICS.COPY_SHA"), () => CopyAsync(commit.Hash));
            AddMenuItem(menu, Tr.T("BASICS.COPY_SHORT_SHA"), () => CopyAsync(commit.ShortHash));
            AddMenuItem(menu, Tr.T("BASICS.COPY_SUMMARY"), () => CopyAsync(commit.Subject));
            AddMenuItem(menu, Tr.T("BASICS.USE_MESSAGE"), () => UseMessageOfAsync(commit.Hash));
            AddCommitActions(menu, commit);
            AddHistoryBrowseItems(menu, commit);
            AddBisectItems(menu, commit);
            AddCustomCommandItems(menu, Urras.Core.Commands.CommandScope.Commit, CurrentContext(commit: commit.Hash));
            if (_settings.Assistant.IsOn)
                AddMenuItem(menu, Tr.T("BASICS.EXPLAIN_COMMIT_AI"), () => ExplainCommitAsync(commit));
        };
        return menu;
    }

    // Open and copy items for the repository tree menu
    private void AddOpenItems(ContextMenu menu, RepositoryNode node)
    {
        string? folder = node.Path ?? node.Source.Folder;
        if (folder == null || !Directory.Exists(folder))
            return;

        AddMenuItem(menu, Tr.T("BASICS.OPEN_FILE_EXPLORER"), () => Report(SystemShell.OpenFolder(folder)));
        if (node.Path != null)
        {
            AddMenuItem(menu, Tr.T("BASICS.OPEN_TERMINAL"),
                        () => Report(SystemShell.OpenShell(_settings.Shell, folder)));
            AddMenuItem(menu, Tr.T("NO_CHANGES.OPEN_IN", ("editorName", EditorName)),
                        () => Report(SystemShell.OpenInEditor(_settings.Editor, folder)));
        }

        AddMenuItem(menu, Tr.T("BASICS.COPY_PATH"), () => CopyAsync(folder));
        if (node.Path != null)
            AddViewOnlineItems(menu, node.Path);
        menu.Items.Add(new Separator());
    }

    // Something went wrong that no action handled; the details are in the crash log
    public void ShowUnexpectedError(Exception exception, string? log)
    {
        SetBusy(false, null);
        SetStatus(Tr.T("BASICS.SOMETHING_WENT_WRONG", ("error", FirstLine(exception.Message))) +
                  (log == null ? string.Empty : " " + Tr.T("BASICS.CLICK_FOR_CRASH_LOG")), true);
        if (log != null)
        {
            _statusFolder = Path.GetDirectoryName(log);
            StatusText.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
            ToolTip.SetTip(StatusText, log);
        }
    }

    // The last run ended without closing normally: a dialog, since the first refresh replaces any status text
    public async Task ShowLastRunEndedAsync(bool logged)
    {
        string title = Tr.T("BASICS.CLOSED_UNEXPECTEDLY");
        if (!logged)
        {
            await Dialogs.ShowTextAsync(this, title, Tr.T("BASICS.NO_ERROR_LEFT"));
            return;
        }

        if (await Dialogs.ConfirmAsync(this, title, Tr.T("BASICS.CRASH_LOG_IN", ("path", CrashLog.DefaultPath)),
                                       Tr.T("BASICS.OPEN_ITS_FOLDER")))
            await Report(SystemShell.OpenFolder(Path.GetDirectoryName(CrashLog.DefaultPath) ?? string.Empty));
    }

    // Show in file explorer, open in the editor, open with the program the system uses for the file
    private void AddLocalFileItems(ContextMenu menu, string fullPath)
    {
        AddMenuItem(menu, Tr.T("NO_CHANGES.SHOW_FILE_EXPLORER"), () => Report(SystemShell.ShowFile(fullPath)));
        AddMenuItem(menu, Tr.T("NO_CHANGES.OPEN_IN", ("editorName", EditorName)),
                    () => Report(SystemShell.OpenInEditor(_settings.Editor, fullPath)));
        AddMenuItem(menu, Tr.T("BASICS.OPEN_DEFAULT_PROGRAM"), () => Report(SystemShell.OpenFile(fullPath)));
    }

    private Task Report(string? error)
    {
        if (error != null)
            SetStatus(error, true);
        return Task.CompletedTask;
    }

    private async Task CopyAsync(string text)
    {
        if (Clipboard == null)
            return;

        await Clipboard.SetTextAsync(text);
        SetStatus(Tr.T("BASICS.COPIED", ("text", text)), false);
    }

    // Settings, About and background fetching

    private static string AppVersion()
    {
        string? version = typeof(MainWindow).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return version ?? typeof(MainWindow).Assembly.GetName().Version?.ToString() ?? "unknown";
    }

    private void RestartAutoFetch()
    {
        _autoFetchTimer.Stop();
        if (_settings.AutoFetchMinutes <= 0)
        {
            AutoFetchText.Text = string.Empty;
            return;
        }

        _autoFetchTimer.Interval = TimeSpan.FromMinutes(_settings.AutoFetchMinutes);
        _autoFetchTimer.Start();
    }

    private async Task FetchSoonAfterStartAsync()
    {
        await Task.Delay(AUTO_FETCH_START_DELAY_MS);
        await UpdateNotificationCountAsync();
        await AutoFetchAsync();
    }

    // Fetches every repository quietly, then refreshes the counts of commits to pull
    private async Task AutoFetchAsync()
    {
        if (_autoFetching || _busy || _settings.AutoFetchMinutes <= 0)
            return;

        _autoFetching = true;
        try
        {
            foreach (string path in _settings.Repositories.ToList())
            {
                if (Directory.Exists(path))
                    await NoteRemoteAsync(path, await new GitRepository(path).FetchAsync(true), true);
            }

            AutoFetchText.Text = Tr.T("BASICS.FETCHED_AT", ("time", DateTime.Now.ToString(DisplayFormats.TimeFormat)));
            await RefreshSummariesAsync();
            await RefreshAsync();
            await UpdateNotificationCountAsync();
        }
        finally
        {
            _autoFetching = false;
        }
    }
}
