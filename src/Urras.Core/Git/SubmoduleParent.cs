namespace Urras.Core.Git;

// The repository a submodule belongs to, where it sits inside it, and the branch .gitmodules says it follows
public sealed record SubmoduleParent(string Path, string ModulePath, string? Branch)
{
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('/', '\\'));

    // Null when the folder is an ordinary repository; only reads files, so the list can ask for every repository
    public static SubmoduleParent? Find(string repository)
    {
        string gitFile = System.IO.Path.Combine(repository, ".git");
        if (!File.Exists(gitFile))
            return null;
        string gitDir;
        try
        {
            gitDir = File.ReadAllText(gitFile).Trim();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        // A submodule's git folder lives in the parent's .git/modules; a worktree's doesn't
        if (!gitDir.StartsWith("gitdir:", StringComparison.Ordinal) ||
            !gitDir.Replace('\\', '/').Contains("/modules/", StringComparison.Ordinal))
            return null;

        DirectoryInfo? folder = Directory.GetParent(System.IO.Path.GetFullPath(repository).TrimEnd('/', '\\'));
        while (folder != null && !Directory.Exists(System.IO.Path.Combine(folder.FullName, ".git")) &&
               !File.Exists(System.IO.Path.Combine(folder.FullName, ".git")))
            folder = folder.Parent;
        if (folder == null)
            return null;

        string modulePath = System.IO.Path.GetRelativePath(folder.FullName, System.IO.Path.GetFullPath(repository))
                                  .Replace('\\', '/').TrimEnd('/');
        return new SubmoduleParent(folder.FullName, modulePath,
                                   BranchIn(System.IO.Path.Combine(folder.FullName, ".gitmodules"), modulePath));
    }

    // The branch = line of the [submodule] section whose path = is this one; "." means the parent's own branch
    public static string? BranchIn(string gitmodules, string modulePath)
    {
        string[] lines;
        try
        {
            lines = File.Exists(gitmodules) ? File.ReadAllLines(gitmodules) : Array.Empty<string>();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        string? path = null;
        string? branch = null;
        foreach (string raw in lines.Append("[end]"))
        {
            string line = raw.Trim();
            if (line.StartsWith('['))
            {
                if (path == modulePath)
                    return branch is { Length: > 0 } and not "." ? branch : null;
                path = null;
                branch = null;
                continue;
            }

            int equals = line.IndexOf('=');
            if (equals <= 0)
                continue;
            string key = line[..equals].Trim();
            string value = line[(equals + 1)..].Trim().Trim('"');
            if (key == "path")
                path = value.Replace('\\', '/').TrimEnd('/');
            else if (key == "branch")
                branch = value;
        }

        return null;
    }
}
