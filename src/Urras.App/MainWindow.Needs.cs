using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Urras.Core.Git;
using Urras.Core.Settings;

namespace Urras.App;

// The line above the repository list: how many repositories wait on each thing, and a filter for each
public partial class MainWindow
{
    private RepositoryNeeds _needsFilter = RepositoryNeeds.None;

    // Only the repositories waiting on the chosen thing, while a badge above the list is picked
    private List<RepositoryTreeNode> FilterByNeeds(List<RepositoryTreeNode> tree)
    {
        if (_needsFilter == RepositoryNeeds.None)
            return tree;
        return RepositoryLayout.Keep(tree, path =>
            _summaries.TryGetValue(RepositoryLayout.Normalize(path), out RepositorySummary? summary) &&
            summary.Needs.HasFlag(_needsFilter));
    }

    private void UpdateNeedsBar()
    {
        List<RepositorySummary> summaries = _settings.Repositories
            .Select(path => _summaries.GetValueOrDefault(RepositoryLayout.Normalize(path)))
            .OfType<RepositorySummary>().ToList();
        NeedsBar.Children.Clear();
        foreach ((RepositoryNeeds need, string what) in StatusChip.Kinds)
        {
            int count = summaries.Count(summary => summary.Needs.HasFlag(need));
            if (count == 0 && _needsFilter != need)
                continue;
            NeedsBar.Children.Add(NeedsButton(need, count, what));
        }

        NeedsBar.IsVisible = NeedsBar.Children.Count > 0;
        // A filter whose repositories are all done again lets go, so the list isn't left empty
        if (_needsFilter != RepositoryNeeds.None && summaries.All(summary => !summary.Needs.HasFlag(_needsFilter)))
        {
            _needsFilter = RepositoryNeeds.None;
            BuildRepositoryTree(false);
        }
    }

    private Button NeedsButton(RepositoryNeeds need, int count, string what)
    {
        bool shown = _needsFilter == need;
        StatusChip chip = StatusChip.Of(need, StatusChip.Symbol(need) + " " + count + " " + StatusChip.Short(need),
                                        count + (count == 1 ? " repository " : " repositories ") + what +
                                        (shown ? ". Only these are shown; click to show all"
                                               : ". Click to show only those"));
        Button button = new Button
        {
            Content = new TextBlock
            {
                Text = chip.Text,
                Foreground = chip.Foreground,
                FontWeight = shown ? FontWeight.Bold : FontWeight.SemiBold,
                TextDecorations = shown ? TextDecorations.Underline : null
            },
            Background = chip.Background,
            BorderBrush = chip.Border,
            BorderThickness = new Thickness(shown ? 2 : 1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 1),
            Margin = new Thickness(0, 0, 6, 4)
        };
        ToolTip.SetTip(button, chip.Tip);
        button.Click += (_, _) =>
        {
            _needsFilter = _needsFilter == need ? RepositoryNeeds.None : need;
            BuildRepositoryTree(false);
            UpdateNeedsBar();
        };
        return button;
    }
}
