using System.Collections.Concurrent;
using Urras.Core.Localization;

namespace Urras.Core.Git;

// A repository found on disk, with the address its origin remote points at
public sealed record FoundRepository(string Path, string? Origin);

// A missing repository and the folders that may be it, the likeliest first
public sealed record MissingMatch(string Missing, IReadOnlyList<FoundRepository> Candidates);

// A drive or folder to look through, with its name and space as Steam shows a library: "Local Disk (C:)"
public sealed record ScanPlace(string Path, string Label, long FreeBytes, long TotalBytes);

// Where a search is: the folder being looked at, and how many of the missing ones have a match so far
public sealed record ScanProgress(string Folder, int Matched, bool Drives);

// What a search found; Early when it stopped as soon as every missing repository had its best match
public sealed record ScanResult(List<MissingMatch> Matches, bool Early);

// Looks through drives for repositories that went missing: by folder name, or by the same origin remote
public static class RepositoryScan
{
    public const int MAX_DEPTH = 8;

    // System folders, caches and build output: nothing to find there, and slow to walk
    private static readonly HashSet<string> Skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Windows.old", "$Recycle.Bin", "System Volume Information", "ProgramData", "AppData", "Recovery",
        "$WinREAgent", "$SysReset", "$WINDOWS.~BT", "Config.Msi", "MSOCache", "PerfLogs", "Program Files",
        "Program Files (x86)", "WindowsApps", "node_modules", "bin", "obj", "build", "out", "target", "packages",
        "_deps", "vendor", "Library", "proc", "sys", "dev", "run", "snap", "boot", "lost+found", "usr", "var", "etc",
        "opt", "tmp"
    };

    // Folders where repositories are usually kept, under the home folder
    private static readonly string[] UsualFolders =
    {
        "Documents/GitHub", "source/repos", "Projects", "projects", "repos", "Repos", "git", "dev", "code", "src",
        "Documents"
    };

    // Hidden and system folders, links and junctions aren't walked: the system's, never a repository's
    private static readonly EnumerationOptions ChildFolders = new EnumerationOptions
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System |
                           (OperatingSystem.IsWindows() ? FileAttributes.Hidden : 0)
    };

    private static int Workers => Math.Clamp(Environment.ProcessorCount, 2, 8);

    // Snap packages and memory folders: mounted, but never where repositories are kept
    private static readonly HashSet<string> Images = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "squashfs", "tmpfs", "devtmpfs", "ramfs"
    };

    // The drives on Windows; elsewhere the home folder and the drives mounted under /media, /mnt and /Volumes
    public static List<ScanPlace> Places()
    {
        List<ScanPlace> places = new List<ScanPlace>();
        if (!OperatingSystem.IsWindows())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (home.Length > 0)
                places.Add(new ScanPlace(home, Tr.T("MISSING.HOME_FOLDER", ("folder", home)),
                                         Space(home, drive => drive.AvailableFreeSpace),
                                         Space(home, drive => drive.TotalSize)));
        }

        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            try
            {
                string root = drive.RootDirectory.FullName;
                bool wanted = OperatingSystem.IsWindows()
                    ? drive.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network
                    : new[] { "/media/", "/mnt/", "/run/media/", "/Volumes/" }.Any(prefix =>
                          root.StartsWith(prefix, StringComparison.Ordinal));
                if (!wanted || !drive.IsReady || drive.TotalSize == 0 || Images.Contains(drive.DriveFormat) ||
                    places.Any(place => Inside(root, place.Path)))
                    continue;
                string name = OperatingSystem.IsWindows()
                    ? (drive.VolumeLabel.Length > 0 ? drive.VolumeLabel : DriveKind(drive.DriveType)) + " (" +
                      root.TrimEnd('\\') + ")"
                    : root;
                places.Add(new ScanPlace(root, name, drive.AvailableFreeSpace, drive.TotalSize));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A drive that went away while being listed
            }
        }

        return places;
    }

    // Every repository under the roots; a repository's own folders aren't walked, nor hidden ones or links
    public static List<FoundRepository> Find(IEnumerable<string> roots, IProgress<string>? progress = null,
                                             CancellationToken cancellation = default, int maxDepth = MAX_DEPTH)
    {
        return Walk(roots, new HashSet<string>(), maxDepth, progress, null, cancellation);
    }

    // Likely places first, then the drives; stops once each missing one has its best possible match
    public static ScanResult Search(IReadOnlyList<string> missing, IReadOnlyDictionary<string, string> addresses,
                                    IEnumerable<string> known, IEnumerable<string> drives, bool thorough,
                                    IProgress<ScanProgress>? progress = null, CancellationToken cancellation = default)
    {
        Tally tally = new Tally(missing, addresses);
        List<string> likely = LikelyPlaces(known.Concat(missing));
        Walk(likely, new HashSet<string>(), MAX_DEPTH, Relay(progress, tally, false),
             thorough ? FollowOnly(tally) : tally.Add, cancellation);
        bool early = !thorough && tally.AllFound;
        if (!early && !cancellation.IsCancellationRequested)
        {
            // What was walked already isn't walked again
            HashSet<string> walked = new HashSet<string>(likely.Select(Normalize), PathComparer);
            Walk(drives, walked, MAX_DEPTH, Relay(progress, tally, true), thorough ? FollowOnly(tally) : tally.Add,
                 cancellation);
            early = !thorough && tally.AllFound && !cancellation.IsCancellationRequested;
        }

        return new ScanResult(Match(missing, addresses, tally.Found), early);
    }

    // Two levels above each known repository, and the usual folders; never a whole drive or home itself
    public static List<string> LikelyPlaces(IEnumerable<string> repositories)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        List<string> places = new List<string>();
        foreach (string repository in repositories)
        {
            string? folder = Path.GetDirectoryName(Normalize(repository));
            for (int level = 0; folder != null && level < 2; level++, folder = Path.GetDirectoryName(folder))
            {
                if (Directory.Exists(folder) && !IsTooBroad(folder, home))
                    places.Add(folder);
            }
        }

        if (home.Length > 0)
            places.AddRange(UsualFolders.Select(name => Path.Combine(home, name)).Where(Directory.Exists));

        // A folder inside another one on the list is walked with it
        List<string> outer = new List<string>();
        foreach (string place in places.Select(Normalize).Distinct(PathComparer).OrderBy(place => place.Length))
        {
            if (!outer.Any(parent => Inside(place, parent) || PathComparer.Equals(place, parent)))
                outer.Add(place);
        }

        return outer;
    }

    // F:\Old\A found at G:\New\A means F:\Old\B is looked for at G:\New\B
    public static IEnumerable<string> MovedTheSameWay(string missing, string found, IEnumerable<string> others)
    {
        // The folders above each, past the names they share at the end
        string oldBase = Normalize(missing);
        string newBase = Normalize(found);
        while (Path.GetDirectoryName(oldBase) is { } oldParent && Path.GetDirectoryName(newBase) is { } newParent &&
               string.Equals(Path.GetFileName(oldBase), Path.GetFileName(newBase), StringComparison.OrdinalIgnoreCase))
        {
            oldBase = oldParent;
            newBase = newParent;
        }

        if (PathComparer.Equals(oldBase, newBase))
            yield break;
        foreach (string other in others)
        {
            string path = Normalize(other);
            if (Inside(path, oldBase))
                yield return Path.Join(newBase, path[oldBase.Length..].TrimStart('/', '\\'));
        }
    }

    // The best match each missing repository has so far; once each has its best possible one, the search can stop
    private sealed class Tally
    {
        private readonly object _lock = new object();
        private readonly IReadOnlyList<string> _missing;
        private readonly string?[] _remotes;
        private readonly int[] _best;
        private readonly ConcurrentDictionary<string, FoundRepository> _found =
            new ConcurrentDictionary<string, FoundRepository>(PathComparer);

        public Tally(IReadOnlyList<string> missing, IReadOnlyDictionary<string, string> addresses)
        {
            _missing = missing;
            _remotes = missing.Select(path => addresses.TryGetValue(path, out string? known) ? SameRemote(known) : null)
                              .ToArray();
            _best = new int[missing.Count];
        }

        public List<FoundRepository> Found => _found.Values.ToList();

        public int Matched
        {
            get
            {
                lock (_lock)
                    return _best.Count(score => score > 0);
            }
        }

        // The name and the remote both match, or the name when no remote is known
        public bool AllFound
        {
            get
            {
                lock (_lock)
                    return _best.Select((score, index) => score >= (_remotes[index] != null ? 3 : 1)).All(good => good);
            }
        }

        // True when that was the last one needed
        public bool Add(FoundRepository repository)
        {
            if (!_found.TryAdd(repository.Path, repository))
                return false;
            List<(string Missing, string Found)> moved = new List<(string, string)>();
            lock (_lock)
            {
                for (int index = 0; index < _missing.Count; index++)
                {
                    int score = Score(_missing[index], _remotes[index], repository);
                    if (score <= _best[index])
                        continue;
                    _best[index] = Math.Max(_best[index], score);
                    moved.Add((_missing[index], repository.Path));
                }
            }

            foreach ((string missing, string found) in moved)
                Follow(missing, found);
            return AllFound;
        }

        // Checks straight away where the others would be if they moved the same way
        private void Follow(string missing, string found)
        {
            foreach (string guess in MovedTheSameWay(missing, found, _missing))
            {
                if (!_found.ContainsKey(guess) && RepositoryImport.IsRepository(guess))
                    Add(new FoundRepository(guess, ReadOrigin(guess)));
            }
        }
    }

    // Walks folders on several threads; onFound returning true stops the walk
    private static List<FoundRepository> Walk(IEnumerable<string> roots, HashSet<string> skip, int maxDepth,
                                              IProgress<string>? progress, Func<FoundRepository, bool>? onFound,
                                              CancellationToken cancellation)
    {
        ConcurrentBag<FoundRepository> found = new ConcurrentBag<FoundRepository>();
        ConcurrentStack<(string Folder, int Depth)> work =
            new ConcurrentStack<(string, int)>(roots.Where(Directory.Exists).Select(root => (root, 0)));
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        int busy = 0;
        Task[] workers = Enumerable.Range(0, Workers).Select(_ => Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                Interlocked.Increment(ref busy);
                if (!work.TryPop(out (string Folder, int Depth) item))
                {
                    // Finished once nothing is left and no worker can add more
                    if (Interlocked.Decrement(ref busy) == 0 && work.IsEmpty)
                        return;
                    Thread.Sleep(1);
                    continue;
                }

                try
                {
                    if (RepositoryImport.IsRepository(item.Folder))
                    {
                        FoundRepository repository = new FoundRepository(item.Folder, ReadOrigin(item.Folder));
                        found.Add(repository);
                        if (onFound?.Invoke(repository) == true)
                            stop.Cancel();
                        continue;
                    }

                    if (item.Depth >= maxDepth)
                        continue;
                    progress?.Report(item.Folder);
                    foreach (string child in Children(item.Folder))
                    {
                        if (skip.Count == 0 || !skip.Contains(child))
                            work.Push((child, item.Depth + 1));
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref busy);
                }
            }
        })).ToArray();
        Task.WaitAll(workers);

        List<FoundRepository> sorted = found.ToList();
        sorted.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
        return sorted;
    }

    private static IProgress<string>? Relay(IProgress<ScanProgress>? progress, Tally tally, bool drives)
    {
        return progress == null ? null : new SyncProgress(folder => progress.Report(
                                                              new ScanProgress(folder, tally.Matched, drives)));
    }

    // A thorough search counts every find, but doesn't stop when each has a match
    private static Func<FoundRepository, bool> FollowOnly(Tally tally)
    {
        return repository =>
        {
            tally.Add(repository);
            return false;
        };
    }

    // Passes on a folder now and then, not every one: each report is a trip to the interface thread
    private sealed class SyncProgress : IProgress<string>
    {
        private static readonly long Every = TimeSpan.FromMilliseconds(100).Ticks;
        private readonly Action<string> _report;
        private long _last;

        public SyncProgress(Action<string> report)
        {
            _report = report;
        }

        public void Report(string value)
        {
            long now = DateTime.UtcNow.Ticks;
            long last = Interlocked.Read(ref _last);
            if (now - last >= Every && Interlocked.CompareExchange(ref _last, now, last) == last)
                _report(value);
        }
    }

    // For each missing repository, the found ones with its origin remote or its folder name; both first
    public static List<MissingMatch> Match(IEnumerable<string> missing, IReadOnlyDictionary<string, string> addresses,
                                           IReadOnlyList<FoundRepository> found)
    {
        List<MissingMatch> matches = new List<MissingMatch>();
        foreach (string path in missing)
        {
            string? address = addresses.TryGetValue(path, out string? known) ? SameRemote(known) : null;
            List<(FoundRepository Repository, int Score)> scored = new List<(FoundRepository, int)>();
            foreach (FoundRepository repository in found)
            {
                int score = Score(path, address, repository);
                if (score > 0)
                    scored.Add((repository, score));
            }

            matches.Add(new MissingMatch(path, scored.OrderByDescending(entry => entry.Score)
                                                     .ThenBy(entry => entry.Repository.Path,
                                                             StringComparer.OrdinalIgnoreCase)
                                                     .Select(entry => entry.Repository).ToList()));
        }

        return matches;
    }

    // The url of the origin remote in the repository's config, or of the first remote when there is no origin
    public static string? ReadOrigin(string repository)
    {
        string? config = ConfigPath(repository);
        if (config == null)
            return null;
        string? section = null;
        string? first = null;
        try
        {
            foreach (string raw in File.ReadLines(config))
            {
                string line = raw.Trim();
                if (line.StartsWith('['))
                    section = line;
                else if (section != null && section.StartsWith("[remote ", StringComparison.Ordinal) &&
                         line.StartsWith("url", StringComparison.Ordinal) && line.IndexOf('=') is var equals and > 0)
                {
                    string url = line[(equals + 1)..].Trim();
                    if (section == "[remote \"origin\"]")
                        return url;
                    first ??= url;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return first;
    }

    // An address over https and the same one over ssh, with or without .git, give the same text
    public static string SameRemote(string url)
    {
        string text = url.Trim().TrimEnd('/');
        if (text.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            text = text[..^4];
        int scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
            text = text[(scheme + 3)..];
        else if (text.IndexOf(':') is var colon and > 0 && !text.Contains('\\'))
            text = text[..colon] + "/" + text[(colon + 1)..];
        int at = text.IndexOf('@');
        if (at >= 0 && at < text.IndexOf('/'))
            text = text[(at + 1)..];
        return text.ToLowerInvariant();
    }

    private static string? ConfigPath(string repository)
    {
        string git = Path.Combine(repository, ".git");
        if (Directory.Exists(git))
            return Path.Combine(git, "config");
        try
        {
            // A worktree or submodule: .git is a file that says where its folder is
            string line = File.ReadLines(git).FirstOrDefault() ?? string.Empty;
            if (!line.StartsWith("gitdir:", StringComparison.Ordinal))
                return null;
            string folder = Path.GetFullPath(Path.Combine(repository, line[7..].Trim()));
            string common = Path.Combine(folder, "commondir");
            if (File.Exists(common))
                folder = Path.GetFullPath(Path.Combine(folder, File.ReadAllText(common).Trim()));
            return Path.Combine(folder, "config");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                              ArgumentException)
        {
            return null;
        }
    }

    // 2 for the same remote, 1 for the same folder name; 3 for both
    private static int Score(string missing, string? remote, FoundRepository repository)
    {
        return (remote != null && repository.Origin != null && SameRemote(repository.Origin) == remote ? 2 : 0) +
               (string.Equals(FolderName(repository.Path), FolderName(missing), StringComparison.OrdinalIgnoreCase)
                    ? 1 : 0);
    }

    private static List<string> Children(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateDirectories("*", ChildFolders)
                .Where(child => !child.Name.StartsWith('.') && !Skipped.Contains(child.Name))
                .Select(child => child.FullName).ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                              System.Security.SecurityException)
        {
            return new List<string>();
        }
    }

    // A drive's root or the home folder itself would be the whole drive search again
    private static bool IsTooBroad(string folder, string home)
    {
        string full = Normalize(folder);
        return Path.GetPathRoot(full) is { } root && PathComparer.Equals(full, Normalize(root)) ||
               home.Length > 0 && PathComparer.Equals(full, Normalize(home));
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static string Normalize(string path)
    {
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        return full.Length > (root?.Length ?? 0) ? full.TrimEnd('/', '\\') : full;
    }

    private static long Space(string folder, Func<DriveInfo, long> read)
    {
        try
        {
            return read(new DriveInfo(folder));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                              ArgumentException)
        {
            return 0;
        }
    }

    // A mount inside the home folder is walked with it
    private static bool Inside(string path, string folder)
    {
        string parent = folder.TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
        return path.StartsWith(parent, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase
                                                                   : StringComparison.Ordinal);
    }

    private static string DriveKind(DriveType type)
    {
        return type switch
        {
            DriveType.Removable => Tr.T("MISSING.REMOVABLE_DISK"),
            DriveType.Network => Tr.T("MISSING.NETWORK_DRIVE"),
            _ => Tr.T("MISSING.LOCAL_DISK")
        };
    }

    private static string FolderName(string path)
    {
        return Path.GetFileName(path.TrimEnd('/', '\\'));
    }
}
