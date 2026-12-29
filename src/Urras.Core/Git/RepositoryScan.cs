namespace Urras.Core.Git;

// A repository found on disk, with the address its origin remote points at
public sealed record FoundRepository(string Path, string? Origin);

// A missing repository and the folders that may be it, the likeliest first
public sealed record MissingMatch(string Missing, IReadOnlyList<FoundRepository> Candidates);

// A drive or folder to look through, with its name and space as Steam shows a library: "Local Disk (C:)"
public sealed record ScanPlace(string Path, string Label, long FreeBytes, long TotalBytes);

// Looks through drives for repositories that went missing: by folder name, or by the same origin remote
public static class RepositoryScan
{
    public const int MAX_DEPTH = 8;

    // System folders, caches and build output: nothing to find there, and slow to walk
    private static readonly HashSet<string> Skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "$Recycle.Bin", "System Volume Information", "ProgramData", "AppData", "Recovery", "$WinREAgent",
        "node_modules", "bin", "obj", "build", "out", "target", "packages", "_deps", "vendor", "Library", "proc",
        "sys", "dev", "run", "snap", "boot", "lost+found"
    };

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
                places.Add(new ScanPlace(home, "Home folder (" + home + ")",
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
        List<FoundRepository> found = new List<FoundRepository>();
        Stack<(string Folder, int Depth)> folders = new Stack<(string, int)>(roots.Select(root => (root, 0)));
        while (folders.Count > 0 && !cancellation.IsCancellationRequested)
        {
            (string folder, int depth) = folders.Pop();
            if (RepositoryImport.IsRepository(folder))
            {
                found.Add(new FoundRepository(folder, ReadOrigin(folder)));
                continue;
            }

            if (depth >= maxDepth)
                continue;
            progress?.Report(folder);
            foreach (string child in Children(folder))
                folders.Push((child, depth + 1));
        }

        found.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
        return found;
    }

    // For each missing repository, the found ones with its origin remote or its folder name; both first
    public static List<MissingMatch> Match(IEnumerable<string> missing, IReadOnlyDictionary<string, string> addresses,
                                           IReadOnlyList<FoundRepository> found)
    {
        List<MissingMatch> matches = new List<MissingMatch>();
        foreach (string path in missing)
        {
            string name = FolderName(path);
            string? address = addresses.TryGetValue(path, out string? known) ? SameRemote(known) : null;
            List<(FoundRepository Repository, int Score)> scored = new List<(FoundRepository, int)>();
            foreach (FoundRepository repository in found)
            {
                int score = (address != null && repository.Origin != null && SameRemote(repository.Origin) == address
                                 ? 2 : 0) +
                            (string.Equals(FolderName(repository.Path), name, StringComparison.OrdinalIgnoreCase)
                                 ? 1 : 0);
                if (score > 0)
                    scored.Add((repository, score));
            }

            matches.Add(new MissingMatch(path, scored.OrderByDescending(entry => entry.Score)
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

    private static List<string> Children(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateDirectories()
                .Where(child => !child.Name.StartsWith('.') && !Skipped.Contains(child.Name) &&
                                !child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                .Select(child => child.FullName).ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                              System.Security.SecurityException)
        {
            return new List<string>();
        }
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
            DriveType.Removable => "Removable Disk",
            DriveType.Network => "Network Drive",
            _ => "Local Disk"
        };
    }

    private static string FolderName(string path)
    {
        return Path.GetFileName(path.TrimEnd('/', '\\'));
    }
}
