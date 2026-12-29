using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// The repository tree: grouped by name, folder or owner, or a manual layout; status labels and group actions
public partial class MainWindow
{
    private const int SUMMARY_PARALLELISM = 4;

    private readonly Dictionary<string, RepositorySummary> _summaries =
        new Dictionary<string, RepositorySummary>(RepositoryLayout.PathComparer);
    private readonly Dictionary<string, RepositoryNode> _repositoryNodes =
        new Dictionary<string, RepositoryNode>(RepositoryLayout.PathComparer);
    private ObservableCollection<RepositoryNode> _rootNodes = new ObservableCollection<RepositoryNode>();
    private RepositoryNode? _contextNode;
    private bool _summariesRunning;
    private bool _summariesPending;
    private bool _rootsLearned;
    private bool _searching;

    private void InitializeRepositoryTree()
    {
        GroupingBox.SelectedIndex = GroupingIndex();
        RepositorySearchBox.TextChanged += (_, _) => BuildRepositoryTree(false);
        RepositorySearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                RepositorySearchBox.Text = string.Empty;
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && FirstRepository(_rootNodes) is { } first)
            {
                // Enter opens the first repository found
                RepositoryTree.SelectedItem = first;
                e.Handled = true;
            }
        };
        GroupingBox.SelectionChanged += async (_, _) => await OnGroupingChangedAsync();
        NewGroupButton.Click += async (_, _) => await NewGroupAsync(null);
        RepositoryTree.SelectionChanged += async (_, _) => await OnTreeSelectionChangedAsync();

        ContextMenu menu = new ContextMenu();
        menu.Opening += (_, _) => FillContextMenu(menu);
        RepositoryTree.ContextMenu = menu;

        // The open repository's name at the top has the same menu as its entry in the list
        ContextMenu titleMenu = new ContextMenu();
        titleMenu.Opening += (_, e) =>
        {
            _contextNode = OpenNode();
            if (_contextNode == null)
            {
                e.Cancel = true;
                return;
            }
            FillContextMenu(titleMenu, single: true);
        };
        RepositoryTitle.ContextMenu = titleMenu;

        // Right-clicking an item selects it, so the menu acts on what was clicked
        RepositoryTree.AddHandler(PointerPressedEvent, (_, e) =>
        {
            PointerPointProperties pressed = e.GetCurrentPoint(RepositoryTree).Properties;
            // A middle click opens the repository in a new tab, as a link does in a browser
            if (pressed.IsMiddleButtonPressed &&
                (e.Source as Control)?.DataContext is RepositoryNode { Path: { } path })
            {
                e.Handled = true;
                _ = OpenInNewTabAsync(path);
                return;
            }
            if (!pressed.IsRightButtonPressed)
                return;

            _contextNode = (e.Source as Control)?.DataContext as RepositoryNode;
            // Right-clicking one of several selected keeps them all, so the menu can act on every one
            if (_contextNode != null && !RepositoryTree.SelectedItems.Contains(_contextNode))
                RepositoryTree.SelectedItem = _contextNode;
        }, RoutingStrategies.Tunnel);

        string? last = _settings.LastRepository;
        if (last != null && _settings.Repositories.Contains(last, RepositoryLayout.PathComparer))
        {
            _repository = new GitRepository(last);
            WatchRepository(last);
            _ = UpdateForkSafelyAsync(last, false);
        }

        InitializeTabs();
        BuildRepositoryTree();
    }

    // Building the tree

    // A search rebuilds the tree on every key, without asking Git about every repository again
    private void BuildRepositoryTree(bool refreshSummaries = true)
    {
        List<RepositoryTreeNode> tree;
        if (_settings.GroupByFolder)
            tree = BuildAutomaticTree();
        else
        {
            _settings.ManualLayout ??= RepositoryLayout.FromTree(BuildAutomaticTree());
            RepositoryLayout.Reconcile(_settings.ManualLayout, _settings.Repositories);
            tree = RepositoryLayout.ToTree(_settings.ManualLayout);
        }

        // While searching, everything found is shown opened up, without changing what is saved as collapsed
        string query = RepositorySearchBox.Text?.Trim() ?? string.Empty;
        _searching = query.Length > 0;
        tree = FilterByNeeds(RepositoryLayout.Filter(tree, query));
        _searching |= _needsFilter != RepositoryNeeds.None;

        _repositoryNodes.Clear();
        _rootNodes = new ObservableCollection<RepositoryNode>(tree.Select(node => CreateNode(node, null)));

        foreach (RepositoryNode node in _rootNodes.SelectMany(root => root.SelfAndDescendants()))
        {
            if (node.Path != null && _summaries.TryGetValue(RepositoryLayout.Normalize(node.Path),
                                                            out RepositorySummary? summary))
                ShowSummary(node, node.Path, summary);
        }

        UpdateGroupDetails();

        _suppressSelection = true;
        RepositoryTree.ItemsSource = _rootNodes;
        _suppressSelection = false;

        SelectCurrentRepositoryNode();
        UpdatePinnedBar();
        UpdateHints();
        if (refreshSummaries)
            _ = RefreshSummariesAsync();
    }

    private static RepositoryNode? FirstRepository(IEnumerable<RepositoryNode> nodes)
    {
        return nodes.SelectMany(node => node.SelfAndDescendants()).FirstOrDefault(node => node.Path != null);
    }

    private RepositoryNode CreateNode(RepositoryTreeNode source, RepositoryNode? parent)
    {
        bool expanded = source.Children.Count == 0 || _searching ||
                        (source.Item?.Group?.IsExpanded ??
                         !_settings.CollapsedFolders.Contains(source.Folder ?? string.Empty,
                                                              RepositoryLayout.PathComparer));
        RepositoryNode node = new RepositoryNode(source, parent, expanded, OnNodeExpandedChanged);

        foreach (RepositoryTreeNode child in source.Children)
            node.Children.Add(CreateNode(child, node));

        if (node.Path != null)
            _repositoryNodes[RepositoryLayout.Normalize(node.Path)] = node;
        if (node.Path != null && !_settings.Repositories.Contains(node.Path, RepositoryLayout.PathComparer))
            node.ShowNotListed();

        return node;
    }

    private void OnNodeExpandedChanged(RepositoryNode node)
    {
        if (_searching)
            return;

        if (node.Source.Item?.Group is LayoutGroup group)
            group.IsExpanded = node.IsExpanded;
        else if (node.Source.Folder is string folder)
        {
            _settings.CollapsedFolders.RemoveAll(existing => RepositoryLayout.PathComparer.Equals(existing, folder));
            if (!node.IsExpanded)
                _settings.CollapsedFolders.Add(folder);
        }

        _settings.Save();
    }

    private void SelectCurrentRepositoryNode()
    {
        if (_repository == null ||
            !_repositoryNodes.TryGetValue(RepositoryLayout.Normalize(_repository.Path), out RepositoryNode? node))
            return;

        for (RepositoryNode? parent = node.Parent; parent != null; parent = parent.Parent)
            parent.IsExpanded = true;

        // Selected after layout, once the expanded groups have created their items
        Dispatcher.UIThread.Post(() =>
        {
            _suppressSelection = true;
            RepositoryTree.SelectedItem = node;
            _suppressSelection = false;
        }, DispatcherPriority.Loaded);
    }

    private async Task OnTreeSelectionChangedAsync()
    {
        // Ctrl- or Shift-clicking more picks them for the menu without switching repository
        if (_suppressSelection || RepositoryTree.SelectedItems.Count > 1 ||
            RepositoryTree.SelectedItem is not RepositoryNode { Path: string path })
            return;

        if (_repository != null && RepositoryLayout.PathComparer.Equals(_repository.Path, path))
            return;

        // A repository found holding listed ones, such as a server with its modules, joins the list as it opens
        if (!_settings.Repositories.Contains(path, RepositoryLayout.PathComparer))
        {
            await AddAndOpenRepositoryAsync(path);
            return;
        }

        await OpenRepositoryAsync(path);
    }

    private async Task OpenRepositoryAsync(string? path)
    {
        LeaveTab();
        EnterTab(path);
        _repository = path == null ? null : new GitRepository(path);
        _status = null;
        _settings.LastRepository = path;
        _settings.Save();

        SummaryBox.Text = string.Empty;
        DescriptionBox.Text = string.Empty;
        AmendBox.IsChecked = false;
        ShowChangesDiff(null, string.Empty);
        ShowCommitDiff(null, string.Empty);
        UpdatePinnedBar();
        UpdateViewOnlineButton();
        ResetListSignatures();
        WatchRepository(path);
        if (ShowIfMissing(path))
            return;
        await RefreshAsync();
        if (path != null)
            await UpdateForkSafelyAsync(path, true);
    }

    // Status labels

    private async Task RefreshSummariesAsync()
    {
        if (_summariesRunning)
        {
            _summariesPending = true;
            return;
        }

        _summariesRunning = true;
        _lastSummaries = DateTime.UtcNow;
        try
        {
            do
            {
                _summariesPending = false;
                using SemaphoreSlim slots = new SemaphoreSlim(SUMMARY_PARALLELISM);
                await Task.WhenAll(_settings.Repositories.ToList().Select(async path =>
                {
                    await slots.WaitAsync();
                    try
                    {
                        await UpdateSummaryAsync(path, false);
                    }
                    finally
                    {
                        slots.Release();
                    }
                }));
                UpdateGroupDetails();
            } while (_summariesPending);

            // Newly known first commits can bring forks together, or split unrelated repositories apart
            if (_rootsLearned)
            {
                _rootsLearned = false;
                _settings.Save();
                if (_settings.GroupByFolder && _settings.Grouping == RepositoryGrouping.Name)
                    BuildRepositoryTree();
            }
        }
        finally
        {
            _summariesRunning = false;
        }
    }

    private async Task UpdateSummaryAsync(string path, bool updateGroups)
    {
        RepositorySummary summary = await RepositorySummary.LoadAsync(path);
        string key = RepositoryLayout.Normalize(path);
        _summaries[key] = summary;
        if (summary.State != RepositoryState.Missing && RemoteIdentity.OriginUrl(path) is { } origin)
            _settings.CloneAddresses[key] = origin;
        if (summary.State != RepositoryState.Missing && !_settings.RootCommits.ContainsKey(key))
        {
            List<string> roots = await new GitRepository(path).GetRootCommitsAsync();
            if (roots.Count > 0)
            {
                _settings.RootCommits[key] = roots;
                _rootsLearned = true;
            }
        }

        if (_repositoryNodes.TryGetValue(key, out RepositoryNode? node))
            ShowSummary(node, path, summary);

        if (updateGroups)
            UpdateGroupDetails();
    }

    private void UpdateGroupDetails()
    {
        foreach (RepositoryNode node in _rootNodes.SelectMany(root => root.SelfAndDescendants()))
            node.UpdateGroupDetail(_summaries);
        UpdateNeedsBar();
    }

    // Adding and removing

    private async Task<string?> PickFolderAsync(string title)
    {
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    private async Task AddRepositoryAsync()
    {
        string? folder = await PickFolderAsync(Tr.T("REPOSITORIES.ADD_REPOSITORY"));
        if (folder == null)
            return;

        string? root = await GitRepository.FindRootAsync(folder);
        if (root == null)
        {
            // A folder holding repositories was most likely meant as "add all of these", not a new repository
            SetStatus(Tr.T("IMPORT.LOOKING_REPOSITORIES", ("folder", folder)), false);
            List<string> inside = await Task.Run(() => RepositoryImport.FindUnder(folder));
            SetStatus(string.Empty, false);
            if (inside.Count > 0)
            {
                int choice = await Dialogs.PickActionAsync(this, Tr.T("REPOSITORIES.NOT_A_REPOSITORY"),
                                                           Tr.Count("REPOSITORIES.FOUND_INSIDE", inside.Count,
                                                                    ("folder", folder)),
                                                           inside.Select(path => Path.GetRelativePath(folder, path))
                                                                 .ToList(),
                                                           Tr.Count("REPOSITORIES.ADD_FOUND", inside.Count),
                                                           Tr.T("REPOSITORIES.CREATE_HERE"));
                if (choice == 0)
                    await AddFoundAsync(inside, string.Empty);
                if (choice != 1)
                    return;
            }
            else if (!await Dialogs.ConfirmAsync(this, Tr.T("REPOSITORIES.NOT_A_REPOSITORY"),
                                                 Tr.T("REPOSITORIES.CREATE_ONE_HERE", ("folder", folder)),
                                                 Tr.T("REPOSITORIES.CREATE_REPOSITORY")))
                return;

            GitResult result = await GitRepository.InitAsync(folder);
            if (!ReportResult(result, Tr.T("REPOSITORIES.CREATED_REPOSITORY")))
                return;
            root = folder;
        }

        await AddAndOpenRepositoryAsync(root);
    }

    private async Task CloneRepositoryAsync()
    {
        string? target = await Dialogs.CloneAsync(this, _settings.CloneFolder);
        if (target == null)
            return;

        _settings.CloneFolder = Path.GetDirectoryName(target);
        SetStatus(Tr.T("REPOSITORIES.CLONED_INTO", ("folder", target)), false);
        await AddAndOpenRepositoryAsync(target);
    }

    private async Task AddAndOpenRepositoryAsync(string path)
    {
        bool added = _settings.AddRepository(path);

        // In a manual layout, a new repository goes into the selected group
        if (added && !_settings.GroupByFolder && _settings.ManualLayout != null &&
            RepositoryTree.SelectedItem is RepositoryNode { Source.Item.Group: LayoutGroup group })
            group.Items.Add(LayoutItem.ForRepository(path));

        _settings.Save();
        BuildRepositoryTree();
        await OpenRepositoryAsync(path);
        SelectCurrentRepositoryNode();
    }

    private async Task RemoveSelectedAsync()
    {
        if (RepositoryTree.SelectedItem is not RepositoryNode node)
            return;

        if (node.IsGroup)
            await RemoveGroupAsync(node);
        else
            await RemoveRepositoryAsync(node);
    }

    private async Task RemoveRepositoryAsync(RepositoryNode node)
    {
        bool remove = await ConfirmIfAsync(_settings.Prompts.RemovingRepositories,
                                           Tr.T("REPOSITORIES.REMOVE_REPOSITORY"),
                                           Tr.T("REPOSITORIES.REMOVE_QUESTION", ("name", node.Name)),
                                           Tr.T("MAIN.REMOVE"));
        if (!remove || node.Path == null)
            return;

        _settings.RemoveRepository(node.Path);
        _settings.Save();

        BuildRepositoryTree();
        await ForgetTabAsync(node.Path);
    }

    private async Task RemoveRepositoriesAsync(List<RepositoryNode> nodes)
    {
        string names = string.Join("\n", nodes.Select(node => "• " + node.Name));
        if (!await Dialogs.ConfirmAsync(this, Tr.T("REPOSITORIES.REMOVE_REPOSITORIES"),
                                        Tr.T("REPOSITORIES.REMOVE_THESE_QUESTION") + "\n\n" + names,
                                        Tr.T("MAIN.REMOVE")))
            return;

        foreach (RepositoryNode node in nodes)
            _settings.RemoveRepository(node.Path!);
        _settings.Save();
        BuildRepositoryTree();
        foreach (RepositoryNode node in nodes)
            await ForgetTabAsync(node.Path!);
    }

    // Context menu

    // The open repository's entry in the list, when it has one
    private RepositoryNode? OpenNode()
    {
        return _repository != null &&
               _repositoryNodes.TryGetValue(RepositoryLayout.Normalize(_repository.Path), out RepositoryNode? node)
            ? node
            : null;
    }

    // single: only for the node itself, even when it is one of several selected in the list
    private void FillContextMenu(ContextMenu menu, bool single = false)
    {
        menu.Items.Clear();
        RepositoryNode? node = _contextNode ?? RepositoryTree.SelectedItem as RepositoryNode;
        _contextNode = null;

        if (node == null)
        {
            AddMenuItem(menu, Tr.T("REPOSITORIES.ADD_REPOSITORY_2"), AddRepositoryAsync);
            AddMenuItem(menu, Tr.T("REPOSITORIES.NEW_GROUP"), () => NewGroupAsync(null));
            return;
        }

        List<RepositoryNode> selected = RepositoryTree.SelectedItems.OfType<RepositoryNode>().ToList();
        if (!single && selected.Count > 1 && selected.Contains(node))
        {
            FillSelectionMenu(menu, selected);
            return;
        }

        if (node.Path != null)
            AddMenuItem(menu, Tr.T("REPOSITORIES.OPEN_NEW_TAB"), () => OpenInNewTabAsync(node.Path));
        AddOpenItems(menu, node);

        AddSyncItems(menu, new[] { node }, Tr.T(node.IsGroup ? "REPOSITORIES.FETCH_ALL" : "REPOSITORIES.FETCH"),
                     node.IsGroup ? null : Tr.T("REPOSITORIES.PULL"), node.IsGroup ? null : Tr.T("REPOSITORIES.PUSH"));
        menu.Items.Add(new Separator());

        if (node.IsGroup)
        {
            AddMenuItem(menu, Tr.T("REPOSITORIES.NEW_GROUP_INSIDE"), () => NewGroupAsync(node));
            AddMenuItem(menu, Tr.T("REPOSITORIES.RENAME"), () => RenameGroupAsync(node));
        }

        AddPinItems(menu, node);
        AddMenuItem(menu, Tr.T("REPOSITORIES.MOVE_UP"), () => MoveAsync(node, -1));
        AddMenuItem(menu, Tr.T("REPOSITORIES.MOVE_DOWN"), () => MoveAsync(node, 1));
        AddMenuItem(menu, Tr.T("REPOSITORIES.MOVE_GROUP"), () => MoveToGroupAsync(node));
        menu.Items.Add(new Separator());
        if (node.Path != null)
            AddMenuItem(menu, Tr.T("REPOSITORIES.REPOSITORY_SETTINGS"), () => RepositorySettingsAsync(node.Path));
        AddMenuItem(menu, node.IsGroup ? Tr.T("REPOSITORIES.REMOVE_GROUP") : Tr.T("REPOSITORIES.REMOVE_LIST"),
                    () => node.IsGroup ? RemoveGroupAsync(node) : RemoveRepositoryAsync(node));
    }

    // Several repositories or groups picked with Ctrl or Shift: the same action on every repository in them
    private void FillSelectionMenu(ContextMenu menu, List<RepositoryNode> selected)
    {
        int count = Repositories(selected).Count;
        AddSyncItems(menu, selected, Tr.Count("REPOSITORIES.FETCH_SEVERAL", count), null, null);
        menu.Items.Add(new Separator());
        List<RepositoryNode> listed = selected.Where(node => node.Path != null).ToList();
        if (listed.Count > 0)
            AddMenuItem(menu, Tr.Count("REPOSITORIES.REMOVE_SEVERAL", listed.Count),
                        () => RemoveRepositoriesAsync(listed));
    }

    // Pull and push show only when some repository needs them, and act on those; null labels say how many
    private void AddSyncItems(ContextMenu menu, IReadOnlyList<RepositoryNode> nodes, string fetch, string? pull,
                              string? push)
    {
        List<string> paths = Repositories(nodes);
        AddMenuItem(menu, fetch, () => RunOnRepositoriesAsync(paths, Tr.T("REPOSITORIES.FETCHED"),
                                                              Tr.T("REPOSITORIES.FETCHING"),
                                                              repository => repository.FetchAsync()));
        // One not looked at yet may well be behind, so it can still be pulled
        List<string> pullable = paths.Where(path => SummaryOf(path) is not { } summary ||
                                                    summary is { Behind: > 0, Upstream: not null }).ToList();
        if (pullable.Count > 0)
            AddMenuItem(menu, pull ?? Tr.Count("REPOSITORIES.PULL_THOSE_BEHIND", pullable.Count),
                        () => RunOnRepositoriesAsync(pullable, Tr.T("REPOSITORIES.PULLED"),
                                                     Tr.T("REPOSITORIES.PULLING"),
                                                     repository => repository.PullAsync()));
        List<string> pushable = paths.Where(path => SummaryOf(path) is { Ahead: > 0, Upstream: not null }).ToList();
        if (pushable.Count > 0)
            AddMenuItem(menu, push ?? Tr.Count("REPOSITORIES.PUSH_THOSE_AHEAD", pushable.Count),
                        () => RunOnRepositoriesAsync(pushable, Tr.T("REPOSITORIES.PUSHED"),
                                                     Tr.T("REPOSITORIES.PUSHING"),
                                                     repository => repository.PushAsync()));
    }

    private static List<string> Repositories(IEnumerable<RepositoryNode> nodes)
    {
        return nodes.SelectMany(node => RepositoryLayout.AllRepositories(node.Source))
            .Distinct(RepositoryLayout.PathComparer).ToList();
    }

    private RepositorySummary? SummaryOf(string path)
    {
        return _summaries.GetValueOrDefault(RepositoryLayout.Normalize(path));
    }

    // Menus and buttons treat _ as an Alt shortcut marker (so 0_Engine showed as 0Engine); doubling it shows it
    private static string Literal(string text)
    {
        return text.Replace("_", "__");
    }

    private static void AddMenuItem(ContextMenu menu, string header, Func<Task> action)
    {
        MenuItem item = new MenuItem { Header = Literal(header) };
        item.Click += async (_, _) => await action();
        menu.Items.Add(item);
    }

    // Organising

    // In the automatic layout, organising first turns the current folder layout into a manual one, after asking
    private async Task<bool> EnsureManualAsync(string change)
    {
        if (!_settings.GroupByFolder)
            return true;

        string replaced = _settings.ManualLayout == null ? string.Empty
                                                         : " " + Tr.T("REPOSITORIES.LAYOUT_REPLACED");
        bool confirm = await Dialogs.ConfirmAsync(
            this, Tr.T("REPOSITORIES.TURN_OFF_GROUPING"),
            Tr.T("REPOSITORIES.TURNS_OFF_GROUPING", ("change", change)) + replaced,
            Tr.T("REPOSITORIES.SWITCH_TO_MANUAL"));
        if (!confirm)
            return false;

        _settings.ManualLayout = RepositoryLayout.FromTree(BuildAutomaticTree());
        _settings.GroupByFolder = false;
        _suppressGrouping = true;
        GroupingBox.SelectedIndex = MANUAL_INDEX;
        _suppressGrouping = false;
        return true;
    }

    // The manual layout entry for a node, also right after an automatic layout was converted
    private LayoutItem? ResolveItem(RepositoryNode? node)
    {
        if (node == null || _settings.ManualLayout == null)
            return null;
        if (node.Source.Item != null)
            return node.Source.Item;
        if (node.Path != null)
            return RepositoryLayout.FindRepository(_settings.ManualLayout, node.Path);
        if (node.Source.Folder != null)
            return RepositoryLayout.FindGroupFromFolder(_settings.ManualLayout, node.Source.Folder);
        return null;
    }

    private void SaveLayout(string status)
    {
        _settings.Save();
        BuildRepositoryTree();
        SetStatus(status, false);
    }

    private async Task NewGroupAsync(RepositoryNode? parent)
    {
        string? name = await Dialogs.PromptAsync(this, Tr.T("REPOSITORIES.NEW_GROUP_TITLE"),
                                                 Tr.T("REPOSITORIES.NEW_GROUP_NAME"));
        if (name == null)
            return;

        string where = parent == null ? string.Empty : Tr.T("REPOSITORIES.INSIDE", ("parent", parent.Name));
        if (!await EnsureManualAsync(Tr.T("REPOSITORIES.NEW_GROUP_WILL_BE_ADDED", ("name", name), ("where", where))))
            return;

        LayoutGroup target = ResolveItem(parent)?.Group ?? _settings.ManualLayout!;
        RepositoryLayout.AddGroup(target, name);
        SaveLayout(Tr.T("REPOSITORIES.ADDED_GROUP", ("name", name)));
    }

    private async Task RenameGroupAsync(RepositoryNode node)
    {
        string? name = await Dialogs.PromptAsync(this, Tr.T("REPOSITORIES.RENAME_GROUP"),
                                                 Tr.T("REPOSITORIES.NEW_NAME_FOR", ("name", node.Name)),
                                                 node.Name);
        if (name == null || name == node.Name)
            return;

        if (!await EnsureManualAsync(Tr.T("REPOSITORIES.WILL_BE_RENAMED", ("old", node.Name), ("name", name))))
            return;

        if (ResolveItem(node)?.Group is LayoutGroup group)
            group.Name = name;
        SaveLayout(Tr.T("REPOSITORIES.RENAMED_GROUP", ("name", name)));
    }

    private async Task MoveAsync(RepositoryNode node, int direction)
    {
        bool up = direction < 0;
        if (!await EnsureManualAsync(Tr.T(up ? "REPOSITORIES.WILL_MOVE_UP" : "REPOSITORIES.WILL_MOVE_DOWN",
                                          ("name", node.Name))))
            return;

        LayoutItem? item = ResolveItem(node);
        if (item == null || !RepositoryLayout.Move(_settings.ManualLayout!, item, direction))
        {
            SaveLayout(Tr.T(up ? "REPOSITORIES.CANT_MOVE_UP" : "REPOSITORIES.CANT_MOVE_DOWN", ("name", node.Name)));
            return;
        }

        SaveLayout(Tr.T(up ? "REPOSITORIES.MOVED_UP" : "REPOSITORIES.MOVED_DOWN", ("name", node.Name)));
    }

    private async Task MoveToGroupAsync(RepositoryNode node)
    {
        // Every group except the node itself and its own groups, plus the top level
        List<RepositoryNode> groups = _rootNodes.SelectMany(root => root.SelfAndDescendants())
            .Where(candidate => candidate.IsGroup && !node.SelfAndDescendants().Contains(candidate))
            .ToList();
        List<string> labels = new List<string> { Tr.T("REPOSITORIES.TOP_LEVEL") };
        labels.AddRange(groups.Select(group => group.FullName));

        string? choice = await Dialogs.ChooseAsync(this, Tr.T("REPOSITORIES.MOVE_TO_GROUP"),
                                                   Tr.T("REPOSITORIES.MOVE_TO", ("name", node.Name)), labels);
        if (choice == null)
            return;

        int index = labels.IndexOf(choice);
        RepositoryNode? target = index > 0 ? groups[index - 1] : null;
        string targetName = target?.FullName ?? Tr.T("REPOSITORIES.THE_TOP_LEVEL");

        if (!await EnsureManualAsync(Tr.T("REPOSITORIES.WILL_MOVE_TO", ("name", node.Name), ("target", targetName))))
            return;

        LayoutItem? item = ResolveItem(node);
        LayoutGroup? targetGroup = target == null ? null : ResolveItem(target)?.Group;
        if (item == null || (target != null && targetGroup == null) ||
            !RepositoryLayout.MoveInto(_settings.ManualLayout!, item, targetGroup))
        {
            SaveLayout(Tr.T("REPOSITORIES.ALREADY_THERE", ("name", node.Name)));
            return;
        }

        SaveLayout(Tr.T("REPOSITORIES.MOVED_TO", ("name", node.Name), ("target", targetName)));
    }

    private async Task RemoveGroupAsync(RepositoryNode node)
    {
        // Switching to manual already asked, so only a manual layout asks here
        bool wasAutomatic = _settings.GroupByFolder;
        if (!await EnsureManualAsync(Tr.T("REPOSITORIES.GROUP_WILL_BE_REMOVED", ("name", node.Name))))
            return;

        bool confirm = wasAutomatic ||
                       await Dialogs.ConfirmAsync(this, Tr.T("REPOSITORIES.REMOVE_GROUP"),
                                                  Tr.T("REPOSITORIES.REMOVE_GROUP_QUESTION", ("name", node.Name)),
                                                  Tr.T("REPOSITORIES.REMOVE_GROUP"));
        if (!confirm)
            return;

        if (ResolveItem(node) is LayoutItem item)
            RepositoryLayout.RemoveGroup(_settings.ManualLayout!, item);
        SaveLayout(Tr.T("REPOSITORIES.REMOVED_GROUP", ("name", node.Name)));
    }

    private const int MANUAL_INDEX = 3;
    private bool _suppressGrouping;

    // Pinned items first, folders laid out as on disk; the rest follows the chosen grouping
    private List<RepositoryTreeNode> BuildAutomaticTree()
    {
        return RepositoryLayout.BuildWithPins(_settings.Repositories, _settings.PinnedFolders, rest =>
            _settings.Grouping switch
            {
                RepositoryGrouping.Folder => RepositoryLayout.BuildByFolder(rest),
                RepositoryGrouping.Owner => RepositoryLayout.BuildByOwner(rest, RemoteIdentity.Read),
                _ => RepositoryLayout.BuildByName(rest, RemoteIdentity.Read, Kin)
            }, _settings.PinnedRepositories);
    }

    // What relates copies of a repository: its remotes and its first commits
    private IReadOnlyCollection<string> Kin(string path)
    {
        List<string> keys = RemoteIdentity.ReadAll(path).Values.Select(remote => remote.Key).ToList();
        if (_settings.RootCommits.TryGetValue(RepositoryLayout.Normalize(path), out List<string>? roots))
            keys.AddRange(roots.Select(root => "root:" + root));
        return keys;
    }

    // Pin a folder group or a repository to the top of the list and to the toolbar
    private void AddPinItems(ContextMenu menu, RepositoryNode node)
    {
        string? folder = node.Source.Folder;
        if (node.IsGroup && folder != null && Directory.Exists(folder))
        {
            bool pinned = _settings.PinnedFolders.Contains(folder, RepositoryLayout.PathComparer);
            AddMenuItem(menu, pinned ? Tr.T("PINS.UNPIN") : Tr.T("REPOSITORIES.PIN"),
                        () => SetPinnedAsync(folder, !pinned));
        }
        else if (node.Path is { } path)
        {
            bool pinned = _settings.PinnedRepositories.Contains(path, RepositoryLayout.PathComparer);
            AddMenuItem(menu, pinned ? Tr.T("PINS.UNPIN") : Tr.T("REPOSITORIES.PIN"),
                        () => SetPinnedRepositoryAsync(path, !pinned));
            AddMenuItem(menu, Tr.T("REPOSITORIES.PIN_FOLDER"), () => PinFolderOfAsync(path));
        }
    }

    private Task SetPinnedRepositoryAsync(string path, bool pinned)
    {
        _settings.PinnedRepositories.RemoveAll(existing => RepositoryLayout.PathComparer.Equals(existing, path));
        if (pinned)
            _settings.PinnedRepositories.Add(path);

        SaveLayout(Tr.T(pinned ? "REPOSITORIES.PINNED" : "REPOSITORIES.UNPINNED", ("name", Path.GetFileName(path))));
        return Task.CompletedTask;
    }

    private async Task PinFolderOfAsync(string repository)
    {
        // The folders above the repository, nearest first, up to (not including) the drive
        List<string> folders = new List<string>();
        for (string? folder = Path.GetDirectoryName(repository);
             folder != null && Path.GetDirectoryName(folder) != null;
             folder = Path.GetDirectoryName(folder))
            folders.Add(folder);

        if (folders.Count == 0)
            return;

        string? chosen = await Dialogs.ChooseAsync(this, Tr.T("REPOSITORIES.PIN_A_FOLDER"),
                                                   Tr.T("REPOSITORIES.PIN_WHICH_FOLDER"), folders);
        if (chosen != null)
            await SetPinnedAsync(chosen, true);
    }

    private Task SetPinnedAsync(string folder, bool pinned)
    {
        _settings.PinnedFolders.RemoveAll(existing => RepositoryLayout.PathComparer.Equals(existing, folder));
        if (pinned)
            _settings.PinnedFolders.Add(folder);

        SaveLayout(Tr.T(pinned ? "REPOSITORIES.PINNED" : "REPOSITORIES.UNPINNED",
                        ("name", Path.GetFileName(folder))));
        return Task.CompletedTask;
    }

    private int GroupingIndex()
    {
        return _settings.GroupByFolder ? (int)_settings.Grouping : MANUAL_INDEX;
    }

    private async Task OnGroupingChangedAsync()
    {
        int index = GroupingBox.SelectedIndex;
        if (_suppressGrouping || index < 0 || index == GroupingIndex())
            return;

        // Leaving the manual layout keeps it, so choosing Manual again brings it back
        if (!_settings.GroupByFolder && index != MANUAL_INDEX)
        {
            bool confirm = await Dialogs.ConfirmAsync(this, Tr.T("REPOSITORIES.AUTOMATIC_GROUPING"),
                                                      Tr.T("REPOSITORIES.GROUP_AUTOMATICALLY_QUESTION"),
                                                      Tr.T("REPOSITORIES.GROUP_AUTOMATICALLY"));
            if (!confirm)
            {
                _suppressGrouping = true;
                GroupingBox.SelectedIndex = MANUAL_INDEX;
                _suppressGrouping = false;
                return;
            }
        }

        _settings.GroupByFolder = index != MANUAL_INDEX;
        if (index != MANUAL_INDEX)
            _settings.Grouping = (RepositoryGrouping)index;
        SaveLayout(index switch
        {
            0 => Tr.T("REPOSITORIES.GROUPING_BY_NAME"),
            1 => Tr.T("REPOSITORIES.GROUPING_BY_FOLDER"),
            2 => Tr.T("REPOSITORIES.GROUPING_BY_OWNER"),
            _ => Tr.T("REPOSITORIES.MANUAL_LAYOUT")
        });
    }

    // Group actions

    private async Task RunOnRepositoriesAsync(IEnumerable<string> repositories, string doneVerb, string busyVerb,
                                              Func<GitRepository, Task<GitResult>> action)
    {
        if (_busy)
            return;

        List<string> paths = repositories.Where(Directory.Exists).ToList();
        if (paths.Count == 0)
        {
            SetStatus(Tr.T("REPOSITORIES.NOTHING_TO_UPDATE_THERE"), false);
            return;
        }

        List<string> failed = new List<string>();
        SetBusy(true, busyVerb + "…");
        try
        {
            for (int i = 0; i < paths.Count; ++i)
            {
                string name = Path.GetFileName(paths[i]);
                SetStatus(Tr.T("REPOSITORIES.WORKING_ON", ("verb", busyVerb), ("number", i + 1),
                               ("total", paths.Count), ("name", name)), false);
                GitResult result = await action(new GitRepository(paths[i]));
                if (!result.Success)
                    failed.Add(name);
            }
        }
        finally
        {
            SetBusy(false, null);
        }

        string count = paths.Count == 1 ? Path.GetFileName(paths[0]) : Tr.Count("TREE.REPOSITORIES", paths.Count);
        if (failed.Count == 0)
            SetStatus(Tr.T("REPOSITORIES.DONE", ("verb", doneVerb), ("what", count)), false);
        else
            SetStatus(Tr.T("REPOSITORIES.DONE_FAILED", ("verb", doneVerb), ("what", count), ("failed", failed.Count),
                           ("names", Words.List(failed))), true);

        await RefreshSummariesAsync();
        await RefreshAsync();
    }
}
