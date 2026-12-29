using Avalonia.Media;
using Urras.Core.Git;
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

    // In the order the badges show, with what each means for a repository
    public static readonly (RepositoryNeeds Need, string What)[] Kinds =
    {
        (RepositoryNeeds.Conflicts, "with merge conflicts to resolve"),
        (RepositoryNeeds.Push, "with commits to push"),
        (RepositoryNeeds.Pull, "with commits to pull"),
        (RepositoryNeeds.Changes, "with changes not committed yet"),
        (RepositoryNeeds.Unpublished, "not published, or with a branch not published"),
        (RepositoryNeeds.Missing, "whose folder can't be found")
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
                         Count(summary.Conflicts, "conflicted file", "conflicted files") + " to resolve"));
        if (summary.Ahead > 0)
            chips.Add(Of(RepositoryNeeds.Push, PUSH + summary.Ahead,
                         Count(summary.Ahead, "commit", "commits") + " to push"));
        if (summary.Behind > 0)
            chips.Add(Of(RepositoryNeeds.Pull, PULL + summary.Behind,
                         Count(summary.Behind, "commit", "commits") + " to pull"));
        int changes = summary.Changes - summary.Conflicts;
        if (changes > 0)
            chips.Add(Of(RepositoryNeeds.Changes, CHANGES + changes,
                         Count(changes, "changed file", "changed files") + ", not committed yet"));
        return chips;
    }

    // A group's badges, counting the repositories in it
    public static List<StatusChip> ForGroup(IReadOnlyList<RepositorySummary> summaries)
    {
        List<StatusChip> chips = new List<StatusChip>();
        foreach ((RepositoryNeeds need, string what) in Kinds)
        {
            int count = summaries.Count(summary => summary.Needs.HasFlag(need));
            if (count > 0)
                chips.Add(Of(need, Symbol(need) + count,
                             Count(count, "repository", "repositories") + " " + what));
        }

        return chips;
    }

    // "to push", for a group's badge and the summary above the list
    public static string Short(RepositoryNeeds need)
    {
        return need switch
        {
            RepositoryNeeds.Push => "to push",
            RepositoryNeeds.Pull => "to pull",
            RepositoryNeeds.Changes => "changed",
            RepositoryNeeds.Conflicts => "conflicted",
            RepositoryNeeds.Unpublished => "unpublished",
            _ => "missing"
        };
    }

    private static string Count(int count, string one, string many)
    {
        return count + " " + (count == 1 ? one : many);
    }
}
