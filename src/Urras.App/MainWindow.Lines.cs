using Avalonia.Controls;
using Urras.Core.Git;
using Urras.Core.Localization;

namespace Urras.App;

// Staging, unstaging and discarding selected lines or whole hunks from the Changes diff
public partial class MainWindow
{
    // Whether the Changes diff shows staged changes; set with the diff
    private bool _changesDiffStaged;

    private void InitializeLineStaging()
    {
        DiffList.SelectionMode = SelectionMode.Multiple;
        ContextMenu menu = new ContextMenu();
        menu.Opening += (_, _) => FillLineMenu(menu);
        DiffList.ContextMenu = menu;
    }

    private HashSet<int> SelectedDiffLines()
    {
        return DiffList.SelectedItems?.OfType<DiffRow>().SelectMany(row => row.RawLines).ToHashSet()
               ?? new HashSet<int>();
    }

    private void FillLineMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        string? diff = _changesDiffText;
        HashSet<int> selected = SelectedDiffLines();
        if (_repository == null || diff == null || selected.Count == 0)
            return;

        HashSet<int> changes = PatchBuilder.AllChanges(diff);
        HashSet<int> lines = selected.Where(changes.Contains).ToHashSet();
        HashSet<int> hunks = selected.SelectMany(line => PatchBuilder.HunkOf(diff, line)).ToHashSet();
        string count = Tr.Count("LINES.LINES", lines.Count);
        int hunkTotal = selected.Select(line => PatchBuilder.HunkOf(diff, line))
                                .Where(hunk => hunk.Count > 0).Select(hunk => hunk.Min()).Distinct().Count();
        string hunkCount = Tr.Count("LINES.HUNKS", Math.Max(hunkTotal, 1));

        if (_changesDiffStaged)
        {
            AddLineItem(menu, Tr.T("LINES.UNSTAGE", ("what", count)), lines, () => UnstageLinesAsync(diff, lines));
            AddLineItem(menu, Tr.T("LINES.UNSTAGE", ("what", hunkCount)), hunks,
                        () => UnstageLinesAsync(diff, hunks));
            return;
        }

        AddLineItem(menu, Tr.T("LINES.STAGE", ("what", count)), lines, () => StageLinesAsync(diff, lines));
        AddLineItem(menu, Tr.T("LINES.STAGE", ("what", hunkCount)), hunks, () => StageLinesAsync(diff, hunks));
        menu.Items.Add(new Separator());
        AddLineItem(menu, Tr.T("LINES.DISCARD", ("what", count)), lines, () => DiscardLinesAsync(diff, lines, count));
        AddLineItem(menu, Tr.T("LINES.DISCARD", ("what", hunkCount)), hunks,
                    () => DiscardLinesAsync(diff, hunks, hunkCount));
    }

    private void AddLineItem(ContextMenu menu, string header, HashSet<int> lines, Func<Task> action)
    {
        MenuItem item = new MenuItem { Header = Literal(header), IsEnabled = lines.Count > 0 };
        item.Click += async (_, _) => await action();
        menu.Items.Add(item);
    }

    private async Task StageLinesAsync(string diff, HashSet<int> lines)
    {
        await RunGitAsync(Tr.T("LINES.STAGING_LINES"), repository => repository.StageLinesAsync(diff, lines),
                          Tr.T("LINES.LINES_STAGED"));
        await ReloadChangesDiffAsync();
    }

    private async Task UnstageLinesAsync(string diff, HashSet<int> lines)
    {
        await RunGitAsync(Tr.T("LINES.UNSTAGING_LINES"), repository => repository.UnstageLinesAsync(diff, lines),
                          Tr.T("LINES.LINES_UNSTAGED"));
        await ReloadChangesDiffAsync();
    }

    private async Task DiscardLinesAsync(string diff, HashSet<int> lines, string what)
    {
        if (!await ConfirmIfAsync(_settings.Prompts.DiscardingChanges, Tr.T("LINES.DISCARD_CHANGES"),
                                  Tr.T("LINES.DISCARD_QUESTION", ("what", what)), Tr.T("COMMON.DISCARD")))
            return;

        if (await RunGitAsync(Tr.T("LINES.DISCARDING_LINES"), repository => repository.DiscardLinesAsync(diff, lines),
                              Tr.T("LINES.LINES_DISCARDED")))
            ShowDiscardCopy();
        await ReloadChangesDiffAsync();
    }

    // The file lists keep their selection on refresh without reloading the diff, so reload it here
    private async Task ReloadChangesDiffAsync()
    {
        ListBox list = _changesDiffStaged ? StagedList : UnstagedList;
        if (list.SelectedItem is FileChange change)
            await ShowSelectedChangeAsync(change, _changesDiffStaged);
        else
            ShowChangesDiff(null, string.Empty);
    }
}
