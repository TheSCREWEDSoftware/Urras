using Avalonia.Controls;
using Avalonia.Media;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// A coloured badge in the repository list: an arrow up and 3 to push, a dot and 5 changed, and so on
public sealed record StatusChip(RepositoryNeeds Need, string Text, string Tip, IBrush Foreground, IBrush Background,
                                IBrush Border)
{
    // Every icon is drawn in the same box, so they line up and sit in the middle of the text
    public const double ICON_SIZE = 10;
    public const double ICON_STROKE = 1.6;

    // Parsed once and shared, as a long list makes many badges
    private static readonly Geometry PushIcon = Geometry.Parse("M5,9 L5,1.5 M1.8,4.7 L5,1.5 L8.2,4.7");
    private static readonly Geometry PullIcon = Geometry.Parse("M5,1 L5,8.5 M1.8,5.3 L5,8.5 L8.2,5.3");
    private static readonly Geometry DotIcon = Geometry.Parse("M1.6,5 A3.4,3.4 0 1 1 8.4,5 A3.4,3.4 0 1 1 1.6,5 Z");
    private static readonly Geometry ConflictIcon = Geometry.Parse("M5,1.2 L5,5.8 M5,8.6 L5,8.6");
    private static readonly Geometry MissingIcon = Geometry.Parse("M2.2,2.2 L7.8,7.8 M7.8,2.2 L2.2,7.8");

    public Geometry Icon => Need switch
    {
        RepositoryNeeds.Push => PushIcon,
        RepositoryNeeds.Pull => PullIcon,
        RepositoryNeeds.Changes or RepositoryNeeds.Unpublished => DotIcon,
        RepositoryNeeds.Conflicts => ConflictIcon,
        _ => MissingIcon
    };

    // Changed is a filled dot; unpublished is the same dot left hollow
    public IBrush? IconFill => Need == RepositoryNeeds.Changes ? Foreground : null;

    // The icon on its own, for badges built in code
    public Control IconControl()
    {
        return new Avalonia.Controls.Shapes.Path
        {
            Data = Icon,
            Fill = IconFill,
            Stroke = Foreground,
            StrokeThickness = ICON_STROKE,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Width = ICON_SIZE,
            Height = ICON_SIZE,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
    }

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
        return new StatusChip(need, text, tip, ThemeBrushes.Get(key), ThemeBrushes.Get(key + ThemeBrushes.FAINT_SUFFIX),
                              ThemeBrushes.Get(key));
    }

    // A repository's own badges, counting commits and files
    public static List<StatusChip> ForRepository(RepositorySummary summary)
    {
        List<StatusChip> chips = new List<StatusChip>();
        if (summary.Conflicts > 0)
            chips.Add(Of(RepositoryNeeds.Conflicts, summary.Conflicts.ToString(Tr.Culture),
                         Tr.Count("NEEDS.FILES_CONFLICTED", summary.Conflicts)));
        if (summary.Ahead > 0)
            chips.Add(Of(RepositoryNeeds.Push, summary.Ahead.ToString(Tr.Culture),
                         Tr.Count("NEEDS.COMMITS_TO_PUSH", summary.Ahead)));
        if (summary.Unpublished > 0)
            chips.Add(Of(RepositoryNeeds.Push, summary.Unpublished.ToString(Tr.Culture),
                         Tr.Count("NEEDS.COMMITS_TO_PUBLISH", summary.Unpublished)));
        if (summary.Behind > 0)
            chips.Add(Of(RepositoryNeeds.Pull, summary.Behind.ToString(Tr.Culture),
                         Tr.Count("NEEDS.COMMITS_TO_PULL", summary.Behind)));
        int changes = summary.Changes - summary.Conflicts;
        if (changes > 0)
            chips.Add(Of(RepositoryNeeds.Changes, changes.ToString(Tr.Culture),
                         Tr.Count("NEEDS.FILES_CHANGED", changes)));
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
                chips.Add(Of(need, count.ToString(Tr.Culture), Tr.Count(key, count)));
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
