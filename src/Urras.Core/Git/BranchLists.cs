using Urras.Core.Localization;

namespace Urras.Core.Git;

// Which branches the branch box offers; the rest stay a search away (Quick Launch, All branches…)
public static class BranchLists
{
    public static readonly string[] MainRemotes = { "origin", "upstream" };

    // Local branches, then origin's and upstream's without a local twin; others (pull request remotes) left out
    public static List<BranchInfo> ForPicker(IEnumerable<BranchInfo> branches)
    {
        List<BranchInfo> all = branches.ToList();
        HashSet<string> local = all.Where(branch => !branch.IsRemote).Select(branch => branch.Name)
                                   .ToHashSet(StringComparer.Ordinal);
        IEnumerable<BranchInfo> remote = all.Where(branch => branch.IsRemote && IsMainRemote(branch.Name) &&
                                                             !local.Contains(LocalName(branch.Name)));
        return all.Where(branch => !branch.IsRemote).Concat(remote).ToList();
    }

    // "feature" for "origin/feature"
    public static string LocalName(string remoteBranch)
    {
        int slash = remoteBranch.IndexOf('/');
        return slash >= 0 ? remoteBranch[(slash + 1)..] : remoteBranch;
    }

    private static bool IsMainRemote(string remoteBranch)
    {
        int slash = remoteBranch.IndexOf('/');
        return slash > 0 && MainRemotes.Contains(remoteBranch[..slash], StringComparer.Ordinal);
    }

    // Default, recently used, then the rest newest first (dates: each branch's last commit); a filter searches all
    public static List<BranchSection> Sections(IReadOnlyList<BranchInfo> branches, string? defaultBranch,
                                               IReadOnlyList<string> recent, string? filter,
                                               IReadOnlyDictionary<string, DateTimeOffset>? dates = null,
                                               BranchPickerOptions? options = null)
    {
        options ??= new BranchPickerOptions();
        branches = branches.Where(branch => branch.IsCurrent || branch.Name == defaultBranch ||
                                            ((options.ShowRemote || !branch.IsRemote) &&
                                             (!options.OnlyWithWork || branch.HasWork))).ToList();
        if (options.ByName)
            dates = null;
        string text = filter?.Trim() ?? string.Empty;
        if (text.Length > 0)
        {
            List<BranchInfo> matches = NewestFirst(branches.Where(branch => branch.Name.Contains(
                                                                      text, StringComparison.OrdinalIgnoreCase)),
                                                   dates);
            return matches.Count == 0 ? new List<BranchSection>()
                                      : new List<BranchSection> { new BranchSection(Tr.T("BRANCH_PICKER.MATCHING"),
                                                                                    matches) };
        }

        List<BranchInfo> offered = ForPicker(branches);
        List<BranchSection> sections = new List<BranchSection>();
        BranchInfo? main = offered.FirstOrDefault(branch => !branch.IsRemote && branch.Name == defaultBranch) ??
                           offered.FirstOrDefault(branch => branch.IsRemote && LocalName(branch.Name) == defaultBranch);
        if (main != null)
            sections.Add(new BranchSection(Tr.T("BRANCH_PICKER.DEFAULT_BRANCH"), new List<BranchInfo> { main }));

        List<BranchInfo> recentBranches = recent.Select(name => offered.FirstOrDefault(branch => !branch.IsRemote &&
                                                                                           branch.Name == name))
                                                .OfType<BranchInfo>().Where(branch => branch != main)
                                                .Distinct().Take(RECENT_COUNT).ToList();
        if (recentBranches.Count > 0)
            sections.Add(new BranchSection(Tr.T("BRANCH_PICKER.RECENT"), recentBranches));

        List<BranchInfo> others = NewestFirst(offered.Where(branch => branch != main &&
                                                                     !recentBranches.Contains(branch)), dates);
        if (others.Count > 0)
            sections.Add(new BranchSection(Tr.T("BRANCH_PICKER.OTHER"), others));
        return sections;
    }

    public const int RECENT_COUNT = 5;

    // Latest commit first; same moment or no date, A-Z; undated ones last
    private static List<BranchInfo> NewestFirst(IEnumerable<BranchInfo> branches,
                                                IReadOnlyDictionary<string, DateTimeOffset>? dates)
    {
        DateTimeOffset When(BranchInfo branch) =>
            dates != null && dates.TryGetValue(branch.Name, out DateTimeOffset date) ? date : DateTimeOffset.MinValue;
        return branches.OrderByDescending(When).ThenBy(branch => branch.Name, StringComparer.OrdinalIgnoreCase)
                       .ToList();
    }
}

// How the branch box lists branches; saved with the settings
public sealed class BranchPickerOptions
{
    // Each branch shows how many commits it has that the default branch doesn't
    public bool CompareWithDefault { get; set; } = true;

    // Only branches with something waiting (to push, pull, publish or add); the default and current always show
    public bool OnlyWithWork { get; set; }

    public bool ShowRemote { get; set; } = true;

    // Other branches A to Z instead of newest first
    public bool ByName { get; set; }
}

// A titled group of branches in the picker
public sealed record BranchSection(string Title, List<BranchInfo> Branches);
