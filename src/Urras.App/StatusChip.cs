using Avalonia.Media;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// A coloured badge in the repository list: ↑3 to push, ↓2 to pull, ●5 changed, !1 conflicted, × missing
public sealed record StatusChip(string Text, string Tip, IBrush Foreground, IBrush Background, IBrush Border)
{
    public const string PUSH = "↑";
    public const string PULL = "↓";
    public const string CHANGES = "●";
    public const string CONFLICTS = "!";
    public const string UNPUBLISHED = "◌";
    public const string MISSING = "×";

    // In the order the badges show, with the text that says how many repositories wait on each
    public static readonly (RepositoryNeeds Need, string Key)[] Kinds =
    {
        (RepositoryNeeds.Conflicts, "NEEDS.REPOSITORIES_CONFLICTED"),
        (RepositoryNeeds.Push, "NEEDS.REPOSITORIES_TO_PUSH"),
        (RepositoryNeeds.Pull, "NEEDS.REPOSITORIES_TO_PULL"),
        (RepositoryNeeds.Changes, "NEEDS.REPOSITORIES_CHANGED"),
        (RepositoryNeeds.Unpublished, "NEEDS.REPOSITORIES_UNPUBLISHED"),
        (RepositoryNeeds.Missing, "NEEDS.REPOSITORIES_MISSING")
    };

    public static StatusChip Of(RepositoryNeeds need, string text, string tip)
    {
        string key = need switch
        {
            RepositoryNeeds.Push => ThemeColours.STATUS_PUSH,
            RepositoryNeeds.Pull => ThemeColours.STATUS_PULL,
            RepositoryNeeds.Changes => ThemeColours.STATUS_CHANGES,
            RepositoryNeeds.Conflicts => ThemeColours.STATUS_CONFLICT,
            RepositoryNeeds.Unpublished => ThemeColours.WARNING,
            _ => ThemeColours.ERROR
        };
        return new StatusChip(text, tip, ThemeBrushes.Get(key), ThemeBrushes.Get(key + ThemeBrushes.FAINT_SUFFIX),
                              ThemeBrushes.Get(key));
    }

    public static string Symbol(RepositoryNeeds need)
    {
        return need switch
        {
            RepositoryNeeds.Push => PUSH,
            RepositoryNeeds.Pull => PULL,
            RepositoryNeeds.Changes => CHANGES,
            RepositoryNeeds.Conflicts => CONFLICTS,
            RepositoryNeeds.Unpublished => UNPUBLISHED,
            _ => MISSING
        };
    }

    // A repository's own badges, counting commits and files
    public static List<StatusChip> ForRepository(RepositorySummary summary)
    {
        List<StatusChip> chips = new List<StatusChip>();
        if (summary.Conflicts > 0)
            chips.Add(Of(RepositoryNeeds.Conflicts, CONFLICTS + summary.Conflicts,
                         Tr.Count("NEEDS.FILES_CONFLICTED", summary.Conflicts)));
        if (summary.Ahead > 0)
            chips.Add(Of(RepositoryNeeds.Push, PUSH + summary.Ahead, Tr.Count("NEEDS.COMMITS_TO_PUSH", summary.Ahead)));
        if (summary.Behind > 0)
            chips.Add(Of(RepositoryNeeds.Pull, PULL + summary.Behind,
                         Tr.Count("NEEDS.COMMITS_TO_PULL", summary.Behind)));
        int changes = summary.Changes - summary.Conflicts;
        if (changes > 0)
            chips.Add(Of(RepositoryNeeds.Changes, CHANGES + changes, Tr.Count("NEEDS.FILES_CHANGED", changes)));
        return chips;
    }

    // A group's badges, counting the repositories in it
    public static List<StatusChip> ForGroup(IReadOnlyList<RepositorySummary> summaries)
    {
        List<StatusChip> chips = new List<StatusChip>();
        foreach ((RepositoryNeeds need, string key) in Kinds)
        {
            int count = summaries.Count(summary => summary.Needs.HasFlag(need));
            if (count > 0)
                chips.Add(Of(need, Symbol(need) + count, Tr.Count(key, count)));
        }

        return chips;
    }

    // "to push", for a group's badge and the summary above the list
    public static string Short(RepositoryNeeds need)
    {
        return Tr.T(need switch
        {
            RepositoryNeeds.Push => "NEEDS.TO_PUSH",
            RepositoryNeeds.Pull => "NEEDS.TO_PULL",
            RepositoryNeeds.Changes => "NEEDS.CHANGED",
            RepositoryNeeds.Conflicts => "NEEDS.CONFLICTED",
            RepositoryNeeds.Unpublished => "NEEDS.UNPUBLISHED",
            _ => "NEEDS.MISSING"
        });
    }
}
