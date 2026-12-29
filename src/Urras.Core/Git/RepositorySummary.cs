namespace Urras.Core.Git;

public enum RepositoryState
{
    // The folder is gone or is no longer a Git repository
    Missing,

    // No remote at all
    LocalOnly,

    // Has a remote, but the current branch has no upstream yet
    NotPublished,

    // The current branch tracks a remote branch
    Published
}

// What a repository is waiting on, for the list's badges, group counts and filters
[Flags]
public enum RepositoryNeeds
{
    None = 0,
    Push = 1,
    Pull = 2,
    Changes = 4,
    Conflicts = 8,
    Unpublished = 16,
    Missing = 32
}

// What the repository list shows next to each repository
public sealed class RepositorySummary
{
    public RepositoryState State { get; init; }
    public string? Branch { get; init; }
    public bool IsDetached { get; init; }
    public string? Upstream { get; init; }
    public int Ahead { get; init; }
    // Commits on a branch with no upstream yet that no remote has: they go up when it's published
    public int Unpublished { get; init; }
    public int Behind { get; init; }
    public int Changes { get; init; }
    public int Conflicts { get; init; }
    public IReadOnlyList<string> Remotes { get; init; } = Array.Empty<string>();

    // Set when this is another repository's submodule, which normally sits at a pinned commit, not on a branch
    public SubmoduleParent? Submodule { get; init; }

    public RepositoryNeeds Needs =>
        State == RepositoryState.Missing ? RepositoryNeeds.Missing
        : (Ahead > 0 || Unpublished > 0 ? RepositoryNeeds.Push : 0) | (Behind > 0 ? RepositoryNeeds.Pull : 0) |
          (Changes > Conflicts ? RepositoryNeeds.Changes : 0) | (Conflicts > 0 ? RepositoryNeeds.Conflicts : 0) |
          (State != RepositoryState.Published && !PinnedSubmodule ? RepositoryNeeds.Unpublished : 0);

    // A submodule at its parent's commit isn't on a branch, and that's how it should be, not unpublished work
    public bool PinnedSubmodule => Submodule != null && IsDetached;

    // "origin" for an upstream of "origin/main"
    public string? UpstreamRemote
    {
        get
        {
            if (Upstream == null)
                return null;

            int slash = Upstream.IndexOf('/');
            return slash > 0 ? Upstream.Substring(0, slash) : Upstream;
        }
    }

    public static async Task<RepositorySummary> LoadAsync(string path)
    {
        // A folder without its own .git would otherwise report the status of a parent repository
        string gitEntry = Path.Combine(path, ".git");
        if (!Directory.Exists(path) || (!Directory.Exists(gitEntry) && !File.Exists(gitEntry)))
            return new RepositorySummary { State = RepositoryState.Missing };

        GitResult statusResult = await GitRunner.RunAsync(path, "--no-optional-locks", "status", "--porcelain=v2",
                                                          "--branch", "-z", "--untracked-files=all");
        if (!statusResult.Success)
            return new RepositorySummary { State = RepositoryState.Missing };

        RepositoryStatus status = GitParsers.ParseStatus(statusResult.Output);
        List<string> remotes = await new GitRepository(path).GetRemotesAsync();

        RepositoryState state = remotes.Count == 0 ? RepositoryState.LocalOnly :
                                status.Upstream == null ? RepositoryState.NotPublished :
                                                          RepositoryState.Published;

        int unpublished = 0;
        if (state == RepositoryState.NotPublished && !status.IsDetached && !status.IsUnborn)
        {
            GitResult count = await GitRunner.RunAsync(path, "rev-list", "--count", "HEAD", "--not", "--remotes");
            unpublished = count.Success && int.TryParse(count.Output.Trim(), out int commits) ? commits : 0;
        }

        int changes = status.Staged.Select(change => change.Path)
            .Concat(status.Unstaged.Select(change => change.Path))
            .Distinct(StringComparer.Ordinal)
            .Count();

        return new RepositorySummary
        {
            State = state,
            Branch = status.Branch,
            IsDetached = status.IsDetached,
            Upstream = status.Upstream,
            Ahead = status.Ahead,
            Unpublished = unpublished,
            Behind = status.Behind,
            Changes = changes,
            Conflicts = status.Unstaged.Count(change => change.Kind == ChangeKind.Conflicted),
            Remotes = remotes,
            Submodule = SubmoduleParent.Find(path)
        };
    }
}
