using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// A group or repository in the repository tree
public sealed class RepositoryNode : INotifyPropertyChanged
{
    private const double MISSING_OPACITY = 0.55;

    private static IBrush MutedBrush => ThemeBrushes.MutedText;
    private static IBrush LocalBrush => ThemeBrushes.Warning;
    private static IBrush MissingBrush => ThemeBrushes.Error;

    private readonly Action<RepositoryNode> _expandedChanged;
    private bool _isExpanded;
    private string _detail;
    private IBrush _detailBrush = MutedBrush;
    private double _itemOpacity = 1.0;

    public RepositoryNode(RepositoryTreeNode source, RepositoryNode? parent, bool isExpanded,
                          Action<RepositoryNode> expandedChanged)
    {
        Source = source;
        Parent = parent;
        _isExpanded = isExpanded;
        _expandedChanged = expandedChanged;
        _detail = source.IsGroup ? string.Empty : "…";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RepositoryTreeNode Source { get; }
    public RepositoryNode? Parent { get; }
    public ObservableCollection<RepositoryNode> Children { get; } = new ObservableCollection<RepositoryNode>();

    public string Name => Source.IsPinned ? "[P] " + Source.Name : Source.Name;
    public string? Path => Source.RepositoryPath;
    public bool IsGroup => Source.IsGroup;
    public FontWeight NameWeight => IsGroup ? FontWeight.SemiBold : FontWeight.Normal;

    // The last of its parent's children, whose guide line ends at its name (see TreeGuides)
    public bool IsLastChild => Parent == null || Parent.Children.Count == 0 || Parent.Children[^1] == this;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
                return;

            _isExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasChips));
            _expandedChanged(this);
        }
    }

    // Coloured badges at the start of the second line: ↑3 to push, ↓2 to pull, ●5 changed, !1 conflicted
    public IReadOnlyList<StatusChip> Chips
    {
        get => _chips;
        private set
        {
            _chips = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasChips));
        }
    }

    // An open group's badges would repeat what the repositories below it show, so only closed ones have them
    public bool HasChips => _chips.Count > 0 && (!IsGroup || !IsExpanded);
    private IReadOnlyList<StatusChip> _chips = Array.Empty<StatusChip>();

    // What the repository waits on, for the filters above the list
    public RepositoryNeeds Needs { get; private set; }

    public string Detail
    {
        get => _detail;
        private set
        {
            _detail = value;
            OnPropertyChanged();
        }
    }

    public IBrush DetailBrush
    {
        get => _detailBrush;
        private set
        {
            _detailBrush = value;
            OnPropertyChanged();
        }
    }

    public double ItemOpacity
    {
        get => _itemOpacity;
        private set
        {
            _itemOpacity = value;
            OnPropertyChanged();
        }
    }

    // "main · origin · ●3" (or "· by azerothcore" for someone else's), "main · local only", "missing: …"
    public void ApplySummary(RepositorySummary summary, string? owner = null)
    {
        if (summary.State == RepositoryState.Missing)
        {
            Detail = Tr.T("TREE.MISSING_FOLDER_NOT_FOUND");
            DetailBrush = MissingBrush;
            Chips = Array.Empty<StatusChip>();
            Needs = summary.Needs;
            ItemOpacity = MISSING_OPACITY;
            return;
        }

        ItemOpacity = 1.0;
        string branch = summary.IsDetached ? "detached" : summary.Branch ?? "?";
        string text;
        IBrush brush = MutedBrush;

        switch (summary.State)
        {
            case RepositoryState.LocalOnly:
            {
                text = Tr.T("TREE.LOCAL_ONLY", ("branch", branch));
                brush = LocalBrush;
                break;
            }
            case RepositoryState.NotPublished:
            {
                text = Tr.T("TREE.NOT_PUBLISHED", ("branch", branch));
                brush = LocalBrush;
                break;
            }
            default:
            {
                text = branch + " · " + summary.UpstreamRemote + (owner == null ? string.Empty : Tr.T("TREE.BY",
                                                                                                      ("owner",
                                                                                                       owner)));
                break;
            }
        }

        // A submodule says whose it is; pinned at its parent's commit, it isn't on a branch to edit
        if (summary.Submodule is { } parent)
        {
            text = summary.PinnedSubmodule ? Tr.T("TREE.SUBMODULE_PINNED", ("parent", parent.Name))
                                           : Tr.T("TREE.SUBMODULE_OF", ("parent", parent.Name)) + " · " + text;
            brush = summary.PinnedSubmodule ? ThemeBrushes.Info : brush;
        }

        Detail = text;
        DetailBrush = brush;
        Chips = StatusChip.ForRepository(summary);
        Needs = summary.Needs;
    }

    // A repository folder holding listed ones, not in the list itself until it's opened
    public void ShowNotListed()
    {
        Detail = Tr.T("TREE.NOT_LIST_OPEN_ADD");
        DetailBrush = MutedBrush;
    }

    // "4 repositories", with a badge for each kind of thing waiting: ↑2 to push, ●1 changed
    public void UpdateGroupDetail(IReadOnlyDictionary<string, RepositorySummary> summaries)
    {
        if (!IsGroup)
            return;

        List<string> repositories = RepositoryLayout.AllRepositories(Source).ToList();
        List<RepositorySummary> known = repositories
            .Select(path => summaries.GetValueOrDefault(RepositoryLayout.Normalize(path)))
            .OfType<RepositorySummary>().ToList();
        Detail = Tr.Count("TREE.REPOSITORIES", repositories.Count);
        DetailBrush = MutedBrush;
        Chips = StatusChip.ForGroup(known);
    }

    public IEnumerable<RepositoryNode> SelfAndDescendants()
    {
        yield return this;
        foreach (RepositoryNode child in Children)
        {
            foreach (RepositoryNode node in child.SelfAndDescendants())
                yield return node;
        }
    }

    // "Echo Flint Engine / 0_Engine"
    public string FullName => Parent == null ? Name : Parent.FullName + " / " + Name;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
