using System.Text.Json.Serialization;
using Urras.Core.Git;
using Urras.Core.Localization;

namespace Urras.Core.Settings;

// One entry of a manual layout: either a repository path or a group
public sealed class LayoutItem
{
    public string? Repository { get; set; }
    public LayoutGroup? Group { get; set; }

    public static LayoutItem ForRepository(string path)
    {
        return new LayoutItem { Repository = path };
    }

    public static LayoutItem ForGroup(LayoutGroup group)
    {
        return new LayoutItem { Group = group };
    }
}

public sealed class LayoutGroup
{
    public string Name { get; set; } = string.Empty;
    public bool IsExpanded { get; set; } = true;

    // The folder this group came from when an automatic layout was turned into a manual one
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceFolder { get; set; }

    public List<LayoutItem> Items { get; set; } = new List<LayoutItem>();
}

// A node of the repository list, built either from folders or from a manual layout
public sealed class RepositoryTreeNode
{
    public RepositoryTreeNode(string name, string? repositoryPath, string? folder, LayoutItem? item)
    {
        Name = name;
        RepositoryPath = repositoryPath;
        Folder = folder;
        Item = item;
    }

    public string Name { get; }
    public string? RepositoryPath { get; }

    // The folder an automatic group stands for; null in manual layouts
    public string? Folder { get; }

    // The manual layout entry this node shows; null in automatic layouts
    public LayoutItem? Item { get; }

    public List<RepositoryTreeNode> Children { get; } = new List<RepositoryTreeNode>();
    public bool IsGroup => RepositoryPath == null;

    // A folder kept as it is on disk whatever the grouping (see AppSettings.PinnedFolders)
    public bool IsPinned { get; init; }
}

public static class RepositoryLayout
{
    // Mirrors the folders on disk, skipping single-folder chains from each drive down to project folders
    public static List<RepositoryTreeNode> BuildByFolder(IEnumerable<string> repositories)
    {
        FolderTrie drives = new FolderTrie(string.Empty, string.Empty);
        foreach (string repository in repositories.Select(Normalize).Distinct(PathComparer))
        {
            string root = Path.GetPathRoot(repository) ?? string.Empty;
            FolderTrie node = drives.Child(root, root);
            string folder = root;
            string parent = Path.GetDirectoryName(repository) ?? root;

            foreach (string segment in RelativeSegments(root, parent))
            {
                folder = Path.Combine(folder, segment);
                node = node.Child(segment, folder);
            }

            node.Repositories.Add(repository);
        }

        List<RepositoryTreeNode> roots = new List<RepositoryTreeNode>();
        foreach (FolderTrie drive in drives.Children)
        {
            // Repositories directly on a drive keep the drive as their group
            if (drive.Repositories.Count > 0)
                roots.Add(ToNode(drive));
            else
                roots.AddRange(drive.Children.Select(child => ToNode(SkipSingleFolders(child))));
        }

        Sort(roots);
        return roots;
    }

    private sealed class FolderTrie
    {
        public FolderTrie(string name, string folder)
        {
            Name = name;
            Folder = folder;
        }

        public string Name { get; }
        public string Folder { get; }
        public List<FolderTrie> Children { get; } = new List<FolderTrie>();
        public List<string> Repositories { get; } = new List<string>();

        public FolderTrie Child(string name, string folder)
        {
            FolderTrie? child = Children.FirstOrDefault(existing => PathComparer.Equals(existing.Folder, folder));
            if (child == null)
            {
                child = new FolderTrie(name, folder);
                Children.Add(child);
            }

            return child;
        }
    }

    private static FolderTrie SkipSingleFolders(FolderTrie node)
    {
        while (node.Repositories.Count == 0 && node.Children.Count == 1 && !RepositoryImport.IsRepository(node.Folder))
            node = node.Children[0];
        return node;
    }

    // One group per repository name, each copy inside named by owner; with kin, only related copies group
    public static List<RepositoryTreeNode> BuildByName(IEnumerable<string> repositories,
                                                       Func<string, RemoteIdentity?> identify,
                                                       Func<string, IReadOnlyCollection<string>>? kin = null)
    {
        List<List<(string Path, RemoteIdentity? Remote)>> families = new List<List<(string, RemoteIdentity?)>>();
        foreach (IGrouping<string, (string Path, RemoteIdentity? Remote)> group in Identify(repositories, identify)
                     .GroupBy(entry => (entry.Remote?.Name ?? Path.GetFileName(entry.Path)).ToLowerInvariant()))
            families.AddRange(kin == null ? new[] { group.ToList() } : Related(group.ToList(), kin));

        // Unrelated repositories that share a name are told apart by owner
        Dictionary<string, int> named = families.GroupBy(family => NameOf(family[0]).ToLowerInvariant())
                                                .ToDictionary(group => group.Key, group => group.Count());
        List<RepositoryTreeNode> roots = new List<RepositoryTreeNode>();
        foreach (List<(string Path, RemoteIdentity? Remote)> copies in families)
        {
            string name = NameOf(copies[0]);
            bool shared = named[name.ToLowerInvariant()] > 1;
            if (shared)
                name += " (" + string.Join(", ", copies.Select(OwnerOf).Distinct(StringComparer.OrdinalIgnoreCase)
                                                       .Order(StringComparer.OrdinalIgnoreCase)) + ")";
            if (copies.Count == 1)
            {
                roots.Add(new RepositoryTreeNode(name, copies[0].Path, null, null));
                continue;
            }

            string key = "name:" + NameOf(copies[0]).ToLowerInvariant() +
                         (shared ? ":" + copies[0].Path.ToLowerInvariant() : string.Empty);
            RepositoryTreeNode node = new RepositoryTreeNode(name, null, key, null);
            foreach ((string path, string label) in Labels(copies, copy => copy.Remote?.Owner ?? "local"))
                node.Children.Add(new RepositoryTreeNode(label, path, null, null));
            roots.Add(node);
        }

        Sort(roots);
        return roots;
    }

    // What matches every word in its name, path or groups' names; a matching group keeps all it holds
    public static List<RepositoryTreeNode> Filter(IEnumerable<RepositoryTreeNode> nodes, string? query)
    {
        // / and \ are the same in a search, so folders can be typed either way on any system
        string[] words = (query ?? string.Empty).Replace('\\', '/').Split(' ', StringSplitOptions.RemoveEmptyEntries |
                                                                               StringSplitOptions.TrimEntries);
        return words.Length == 0 ? nodes.ToList() : FilterNodes(nodes, words, string.Empty);
    }

    // Only the repositories keep accepts, and the groups holding them
    public static List<RepositoryTreeNode> Keep(IEnumerable<RepositoryTreeNode> nodes, Func<string, bool> keep)
    {
        List<RepositoryTreeNode> kept = new List<RepositoryTreeNode>();
        foreach (RepositoryTreeNode node in nodes)
        {
            if (node.RepositoryPath != null)
            {
                if (keep(node.RepositoryPath))
                    kept.Add(node);
                continue;
            }

            List<RepositoryTreeNode> children = Keep(node.Children, keep);
            if (children.Count == 0)
                continue;
            RepositoryTreeNode copy = new RepositoryTreeNode(node.Name, node.RepositoryPath, node.Folder, node.Item)
            {
                IsPinned = node.IsPinned
            };
            copy.Children.AddRange(children);
            kept.Add(copy);
        }

        return kept;
    }

    private static List<RepositoryTreeNode> FilterNodes(IEnumerable<RepositoryTreeNode> nodes, string[] words,
                                                        string groups)
    {
        List<RepositoryTreeNode> kept = new List<RepositoryTreeNode>();
        foreach (RepositoryTreeNode node in nodes)
        {
            string text = (groups + " " + node.Name + " " + (node.RepositoryPath ?? string.Empty)).Replace('\\', '/');
            if (words.All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase)))
            {
                kept.Add(node);
                continue;
            }

            if (node.Children.Count == 0)
                continue;

            List<RepositoryTreeNode> children = FilterNodes(node.Children, words, groups + " " + node.Name);
            if (children.Count == 0)
                continue;

            RepositoryTreeNode copy = new RepositoryTreeNode(node.Name, node.RepositoryPath, node.Folder, node.Item)
            {
                IsPinned = node.IsPinned
            };
            copy.Children.AddRange(children);
            kept.Add(copy);
        }

        return kept;
    }

    private static string OwnerOf((string Path, RemoteIdentity? Remote) copy)
    {
        return copy.Remote?.Owner ?? Path.GetFileName(Path.GetDirectoryName(copy.Path)) ?? "local";
    }

    private static string NameOf((string Path, RemoteIdentity? Remote) copy)
    {
        return copy.Remote?.Name ?? Path.GetFileName(copy.Path);
    }

    // Splits same-named copies into families: two are related when they share any kin key
    private static List<List<(string Path, RemoteIdentity? Remote)>> Related(
        List<(string Path, RemoteIdentity? Remote)> copies, Func<string, IReadOnlyCollection<string>> kin)
    {
        int[] family = Enumerable.Range(0, copies.Count).ToArray();
        int Find(int index) => family[index] == index ? index : family[index] = Find(family[index]);

        Dictionary<string, int> owners = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < copies.Count; ++i)
        {
            foreach (string key in kin(copies[i].Path))
            {
                if (owners.TryGetValue(key, out int other))
                    family[Find(i)] = Find(other);
                else
                    owners[key] = i;
            }
        }

        return Enumerable.Range(0, copies.Count).GroupBy(Find)
                         .Select(group => group.Select(index => copies[index]).ToList()).ToList();
    }

    // One group per owner, like GitHub Desktop; repositories without a remote go under Other
    public static List<RepositoryTreeNode> BuildByOwner(IEnumerable<string> repositories,
                                                        Func<string, RemoteIdentity?> identify)
    {
        List<RepositoryTreeNode> roots = new List<RepositoryTreeNode>();
        foreach (IGrouping<string, (string Path, RemoteIdentity? Remote)> group in Identify(repositories, identify)
                     .GroupBy(entry => entry.Remote?.Owner ?? Tr.T("REPOSITORIES.OTHER_OWNER"),
                              StringComparer.OrdinalIgnoreCase))
        {
            List<(string Path, RemoteIdentity? Remote)> copies = group.ToList();
            RepositoryTreeNode node = new RepositoryTreeNode(copies[0].Remote?.Owner ??
                                                             Tr.T("REPOSITORIES.OTHER_OWNER"), null,
                                                             "owner:" + group.Key.ToLowerInvariant(), null);
            foreach ((string path, string label) in Labels(copies,
                                                           copy => copy.Remote?.Name ?? Path.GetFileName(copy.Path)))
                node.Children.Add(new RepositoryTreeNode(label, path, null, null));
            roots.Add(node);
        }

        Sort(roots);
        return roots;
    }

    private static List<(string Path, RemoteIdentity? Remote)> Identify(IEnumerable<string> repositories,
                                                                        Func<string, RemoteIdentity?> identify)
    {
        return repositories.Select(Normalize).Distinct(PathComparer)
                           .Select(path => (path, identify(path))).ToList();
    }

    // Two copies with the same label (two clones of one fork) also show their folder name
    private static IEnumerable<(string Path, string Label)> Labels(List<(string Path, RemoteIdentity? Remote)> copies,
                                                                  Func<(string Path, RemoteIdentity? Remote), string>
                                                                      label)
    {
        foreach ((string Path, RemoteIdentity? Remote) copy in copies)
        {
            string text = label(copy);
            List<string> twins = copies.Where(other => string.Equals(label(other), text,
                                                                     StringComparison.OrdinalIgnoreCase))
                                       .Select(other => other.Path).ToList();
            if (twins.Count == 1)
            {
                yield return (copy.Path, text);
                continue;
            }

            // The folder's name tells them apart, or its parent's when the folders share a name
            bool sameNames = twins.Select(System.IO.Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase)
                                  .Count() < twins.Count;
            string where = sameNames ? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(copy.Path) ?? "")
                                     : System.IO.Path.GetFileName(copy.Path);
            // A folder at the top of a drive has no parent name, so the drive (F:) tells it apart instead
            if (where.Length == 0)
                where = System.IO.Path.GetPathRoot(copy.Path)?.TrimEnd('\\', '/') ?? string.Empty;
            if (where.Length == 0)
                where = copy.Path;
            yield return (copy.Path, text + " (" + where + ")");
        }
    }

    // Pinned repositories, then pinned folders as on disk, then the rest; a pin in a pinned folder is covered
    public static List<RepositoryTreeNode> BuildWithPins(IEnumerable<string> repositories,
                                                         IEnumerable<string> pinnedFolders,
                                                         Func<IEnumerable<string>, List<RepositoryTreeNode>> groupRest,
                                                         IEnumerable<string>? pinnedRepositories = null)
    {
        List<string> all = repositories.Select(Normalize).Distinct(PathComparer).ToList();
        List<string> pins = pinnedFolders.Select(Normalize).Distinct(PathComparer).ToList();
        pins = pins.Where(pin => !pins.Any(other => !PathComparer.Equals(other, pin) && IsInside(pin, other)))
                   .ToList();

        List<RepositoryTreeNode> roots = new List<RepositoryTreeNode>();
        HashSet<string> placed = new HashSet<string>(PathComparer);
        foreach (string repository in (pinnedRepositories ?? Enumerable.Empty<string>()).Select(Normalize)
                     .Where(path => all.Contains(path, PathComparer) && !pins.Any(pin => IsInside(path, pin)))
                     .Distinct(PathComparer))
        {
            roots.Add(new RepositoryTreeNode(Path.GetFileName(repository), repository, null, null) { IsPinned = true });
            placed.Add(repository);
        }

        foreach (string pin in pins)
        {
            List<string> inside = all.Where(repository => IsInside(repository, pin)).ToList();
            if (inside.Count == 0)
                continue;

            FolderTrie root = new FolderTrie(FolderName(pin), pin);
            foreach (string repository in inside)
            {
                FolderTrie node = root;
                string folder = pin;
                foreach (string segment in RelativeSegments(pin, Path.GetDirectoryName(repository) ?? pin))
                {
                    folder = Path.Combine(folder, segment);
                    node = node.Child(segment, folder);
                }

                node.Repositories.Add(repository);
                placed.Add(repository);
            }

            RepositoryTreeNode pinned = ToNode(root, pinned: true);
            Sort(pinned.Children);
            roots.Add(pinned);
        }

        roots.AddRange(groupRest(all.Where(repository => !placed.Contains(repository)).ToList()));
        return roots;
    }

    // Strictly inside: a folder is not inside itself
    private static bool IsInside(string path, string folder)
    {
        string prefix = folder.Replace('\\', '/').TrimEnd('/') + "/";
        return path.Replace('\\', '/').StartsWith(prefix, OperatingSystem.IsWindows()
                                                              ? StringComparison.OrdinalIgnoreCase
                                                              : StringComparison.Ordinal);
    }

    private static RepositoryTreeNode ToNode(FolderTrie folder, bool pinned = false, bool compact = false)
    {
        // A chain of folders holding only the next folder shows as one group, such as steamapps/common/Game
        string name = FolderName(folder.Folder);
        while (compact && folder.Repositories.Count == 0 && folder.Children.Count == 1 &&
               !RepositoryImport.IsRepository(folder.Folder))
        {
            folder = folder.Children[0];
            name += Path.DirectorySeparatorChar + FolderName(folder.Folder);
        }

        // A folder that is itself a repository, such as a server holding its modules, opens as one
        string? repository = folder.Repositories.Count == 0 && RepositoryImport.IsRepository(folder.Folder)
            ? folder.Folder
            : null;
        RepositoryTreeNode node = new RepositoryTreeNode(name, repository, folder.Folder, null)
        {
            IsPinned = pinned
        };
        AddChildren(node, folder);
        return node;
    }

    // Subfolders, then repositories; a repository whose folder holds others carries them below it
    private static void AddChildren(RepositoryTreeNode node, FolderTrie folder)
    {
        HashSet<string> holding = new HashSet<string>(PathComparer);
        foreach (FolderTrie child in folder.Children)
        {
            string? owner = folder.Repositories.FirstOrDefault(path => PathComparer.Equals(path, child.Folder));
            if (owner == null)
            {
                node.Children.Add(ToNode(child, compact: true));
                continue;
            }

            holding.Add(owner);
            RepositoryTreeNode parent = new RepositoryTreeNode(Path.GetFileName(owner), owner, child.Folder, null);
            AddChildren(parent, child);
            node.Children.Add(parent);
        }

        foreach (string repository in folder.Repositories.Where(path => !holding.Contains(path)))
            node.Children.Add(new RepositoryTreeNode(Path.GetFileName(repository), repository, null, null));
    }

    // Turns an automatic layout into a manual one that looks the same
    public static LayoutGroup FromTree(IEnumerable<RepositoryTreeNode> nodes)
    {
        LayoutGroup root = new LayoutGroup();
        AddNodes(root, nodes);
        return root;
    }

    public static List<RepositoryTreeNode> ToTree(LayoutGroup root)
    {
        List<RepositoryTreeNode> nodes = new List<RepositoryTreeNode>();
        foreach (LayoutItem item in root.Items)
        {
            if (item.Repository != null)
                nodes.Add(new RepositoryTreeNode(Path.GetFileName(item.Repository), item.Repository, null, item));
            else if (item.Group != null)
            {
                RepositoryTreeNode node = new RepositoryTreeNode(item.Group.Name, null, null, item);
                node.Children.AddRange(ToTree(item.Group));
                nodes.Add(node);
            }
        }

        return nodes;
    }

    // Drops repositories that are no longer in the list and adds new ones at the end of the top level
    public static void Reconcile(LayoutGroup root, IReadOnlyCollection<string> repositories)
    {
        HashSet<string> known = new HashSet<string>(repositories.Select(Normalize), PathComparer);
        RemoveWhere(root, path => !known.Contains(Normalize(path)));

        HashSet<string> placed = new HashSet<string>(AllRepositories(root).Select(Normalize), PathComparer);
        foreach (string repository in repositories)
        {
            if (placed.Add(Normalize(repository)))
                root.Items.Add(LayoutItem.ForRepository(repository));
        }
    }

    public static IEnumerable<string> AllRepositories(LayoutGroup group)
    {
        foreach (LayoutItem item in group.Items)
        {
            if (item.Repository != null)
                yield return item.Repository;
            else if (item.Group != null)
            {
                foreach (string repository in AllRepositories(item.Group))
                    yield return repository;
            }
        }
    }

    public static IEnumerable<string> AllRepositories(RepositoryTreeNode node)
    {
        if (node.RepositoryPath != null)
            yield return node.RepositoryPath;

        foreach (RepositoryTreeNode child in node.Children)
        {
            foreach (string repository in AllRepositories(child))
                yield return repository;
        }
    }

    public static IEnumerable<LayoutGroup> AllGroups(LayoutGroup group)
    {
        foreach (LayoutItem item in group.Items)
        {
            if (item.Group == null)
                continue;

            yield return item.Group;
            foreach (LayoutGroup nested in AllGroups(item.Group))
                yield return nested;
        }
    }

    public static LayoutGroup? FindParent(LayoutGroup root, LayoutItem target)
    {
        if (root.Items.Contains(target))
            return root;

        foreach (LayoutItem item in root.Items)
        {
            if (item.Group == null)
                continue;

            LayoutGroup? parent = FindParent(item.Group, target);
            if (parent != null)
                return parent;
        }

        return null;
    }

    public static LayoutItem? FindRepository(LayoutGroup root, string path)
    {
        foreach (LayoutItem item in root.Items)
        {
            if (item.Repository != null && PathComparer.Equals(Normalize(item.Repository), Normalize(path)))
                return item;

            if (item.Group != null && FindRepository(item.Group, path) is LayoutItem found)
                return found;
        }

        return null;
    }

    public static LayoutItem? FindGroupFromFolder(LayoutGroup root, string folder)
    {
        foreach (LayoutItem item in root.Items)
        {
            if (item.Group == null)
                continue;

            if (item.Group.SourceFolder != null && PathComparer.Equals(item.Group.SourceFolder, folder))
                return item;

            if (FindGroupFromFolder(item.Group, folder) is LayoutItem found)
                return found;
        }

        return null;
    }

    // Moves an entry one place up or down among its siblings; returns false at either end
    public static bool Move(LayoutGroup root, LayoutItem item, int direction)
    {
        LayoutGroup? parent = FindParent(root, item);
        if (parent == null)
            return false;

        int index = parent.Items.IndexOf(item);
        int target = index + Math.Sign(direction);
        if (target < 0 || target >= parent.Items.Count)
            return false;

        parent.Items.RemoveAt(index);
        parent.Items.Insert(target, item);
        return true;
    }

    // Moves an entry to the end of another group, or of the top level when target is null
    public static bool MoveInto(LayoutGroup root, LayoutItem item, LayoutGroup? target)
    {
        LayoutGroup destination = target ?? root;
        LayoutGroup? parent = FindParent(root, item);
        if (parent == null || parent == destination)
            return false;

        // A group can't go inside itself or one of its own groups
        if (item.Group != null && (item.Group == destination || AllGroups(item.Group).Contains(destination)))
            return false;

        parent.Items.Remove(item);
        destination.Items.Add(item);
        return true;
    }

    public static LayoutItem AddGroup(LayoutGroup parent, string name)
    {
        LayoutItem item = LayoutItem.ForGroup(new LayoutGroup { Name = name });
        parent.Items.Add(item);
        return item;
    }

    // Removes a group but keeps what was in it, in its place
    public static bool RemoveGroup(LayoutGroup root, LayoutItem item)
    {
        LayoutGroup? parent = FindParent(root, item);
        if (parent == null || item.Group == null)
            return false;

        int index = parent.Items.IndexOf(item);
        parent.Items.RemoveAt(index);
        parent.Items.InsertRange(index, item.Group.Items);
        return true;
    }

    public static void RemoveRepository(LayoutGroup root, string path)
    {
        RemoveWhere(root, repository => PathComparer.Equals(Normalize(repository), Normalize(path)));
    }

    public static void MoveRepository(LayoutGroup group, string from, string to)
    {
        foreach (LayoutItem item in group.Items)
        {
            if (item.Repository != null && PathComparer.Equals(Normalize(item.Repository), Normalize(from)))
                item.Repository = to;
            else if (item.Group != null)
                MoveRepository(item.Group, from, to);
        }
    }

    // Two spellings of one folder, such as with a trailing slash, or in another letter case on Windows
    public static bool SamePath(string first, string second)
    {
        return PathComparer.Equals(Normalize(first), Normalize(second));
    }

    public static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static string Normalize(string path)
    {
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        return full.Length > (root?.Length ?? 0) ? full.TrimEnd('/', '\\') : full;
    }

    private static void AddNodes(LayoutGroup group, IEnumerable<RepositoryTreeNode> nodes)
    {
        foreach (RepositoryTreeNode node in nodes)
        {
            // A repository holding others is followed by them, as a manual layout keeps groups and repositories apart
            if (node.RepositoryPath != null)
            {
                group.Items.Add(LayoutItem.ForRepository(node.RepositoryPath));
                AddNodes(group, node.Children);
                continue;
            }

            LayoutGroup child = new LayoutGroup { Name = node.Name, SourceFolder = node.Folder };
            AddNodes(child, node.Children);
            group.Items.Add(LayoutItem.ForGroup(child));
        }
    }

    private static void RemoveWhere(LayoutGroup group, Func<string, bool> predicate)
    {
        group.Items.RemoveAll(item => item.Repository != null && predicate(item.Repository));
        foreach (LayoutItem item in group.Items)
        {
            if (item.Group != null)
                RemoveWhere(item.Group, predicate);
        }
    }

    private static void Sort(List<RepositoryTreeNode> nodes)
    {
        nodes.Sort((first, second) => StringComparer.OrdinalIgnoreCase.Compare(first.Name, second.Name));
        foreach (RepositoryTreeNode node in nodes)
            Sort(node.Children);
    }

    private static IEnumerable<string> RelativeSegments(string ancestor, string folder)
    {
        string relative = Path.GetRelativePath(ancestor, folder);
        if (relative == ".")
            return Array.Empty<string>();

        return relative.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
    }

    private static string FolderName(string folder)
    {
        string name = Path.GetFileName(folder.TrimEnd('/', '\\'));
        return name.Length > 0 ? name : folder;
    }
}
