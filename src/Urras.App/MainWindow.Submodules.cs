using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// A submodule says whose it is, and whether it can be edited: pinned at a commit it isn't on a branch
public partial class MainWindow
{
    private const int SHORT_HASH = 7;
    private static readonly Avalonia.Media.FontFamily CodeFont =
        new Avalonia.Media.FontFamily("Cascadia Mono, Consolas, Menlo, monospace");
    private SubmoduleParent? _submoduleParent;
    private string? _submoduleBranch;

    private void InitializeSubmoduleBanner()
    {
        SubmoduleBranchButton.Click += async (_, _) => await SwitchSubmoduleToBranchAsync();
        SubmoduleParentButton.Click += async (_, _) =>
        {
            if (_submoduleParent is { } parent)
                await AddAndOpenRepositoryAsync(parent.Path);
        };
    }

    private async Task ShowSubmoduleAsync(RepositoryStatus status)
    {
        _submoduleParent = _repository == null ? null : SubmoduleParent.Find(_repository.Path);
        SubmoduleBanner.IsVisible = _submoduleParent != null;
        if (_submoduleParent is not { } parent || _repository == null)
            return;

        SubmoduleParentButton.Content = Tr.T("SUBMODULE.OPEN_PARENT", ("parent", parent.Name));
        SubmoduleBranchButton.IsVisible = status.IsDetached;
        string folder = _repository.Path;
        Dictionary<string, Func<Control>> names = new Dictionary<string, Func<Control>>
        {
            ["parent"] = () => CodeChip(parent.Name, Tr.T("SUBMODULE.OPEN_PARENT", ("parent", parent.Name)),
                                        () => AddAndOpenRepositoryAsync(parent.Path)),
            ["path"] = () => CodeChip(parent.ModulePath, Tr.T("BASICS.OPEN_FILE_EXPLORER"),
                                      () => Report(SystemShell.OpenFolder(folder)))
        };
        if (!status.IsDetached)
        {
            string branch = status.Branch ?? "?";
            names["branch"] = () => CodeChip(branch, null, null);
            ShowTemplate(SubmoduleText, Tr.T("SUBMODULE.ON_BRANCH"), names);
            return;
        }

        string hash = status.HeadCommit ?? "?";
        _submoduleBranch = parent.Branch ?? await _repository.GetDefaultBranchAsync();
        string shortHash = hash.Length > SHORT_HASH ? hash[..SHORT_HASH] : hash;
        string follows = _submoduleBranch;
        names["commit"] = () => CodeChip(shortHash, Tr.T("SUBMODULE.COPY_COMMIT", ("hash", hash)),
                                         () => CopyAsync(hash));
        names["branch"] = () => CodeChip(follows, null, null);
        ShowTemplate(SubmoduleText, Tr.T("SUBMODULE.PINNED"), names);
        SubmoduleBranchButton.Content = Tr.T("SUBMODULE.SWITCH", ("branch", _submoduleBranch));
    }

    // A text with {{name}} places, each filled with a new chip; names it doesn't have stay as written
    private static void ShowTemplate(TextBlock block, string template,
                                     IReadOnlyDictionary<string, Func<Control>> names)
    {
        InlineCollection inlines = new InlineCollection();
        int start = 0;
        foreach (Match match in PlaceholderRegex().Matches(template))
        {
            if (!names.TryGetValue(match.Groups[1].Value, out Func<Control>? chip))
                continue;
            if (match.Index > start)
                inlines.Add(new Run(template[start..match.Index]));
            inlines.Add(new InlineUIContainer(chip()));
            start = match.Index + match.Length;
        }

        if (start < template.Length)
            inlines.Add(new Run(template[start..]));
        block.Inlines = inlines;
    }

    // A name or hash in a code font on a faint background; one that does something shows a hand and a tip
    private Border CodeChip(string text, string? tip, Func<Task>? click)
    {
        Border chip = new Border
        {
            Background = ThemeBrushes.Get(ThemeColours.BADGE),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 0),
            Margin = new Thickness(1, 0),
            Child = new TextBlock { Text = text, FontFamily = CodeFont }
        };
        if (click == null)
            return chip;
        // Links are in the accent colour, so what can be clicked stands out from what can't
        if (chip.Child is TextBlock label)
            label.Foreground = ThemeBrushes.Get(ThemeColours.ACCENT);
        chip.Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(chip, tip);
        chip.PointerPressed += async (_, e) =>
        {
            e.Handled = true;
            await click();
        };
        return chip;
    }

    [GeneratedRegex(@"\{\{(\w+)\}\}")]
    private static partial Regex PlaceholderRegex();

    // git switch makes a local branch tracking origin's when there isn't one yet
    private async Task SwitchSubmoduleToBranchAsync()
    {
        if (_submoduleBranch is not { } branch)
            return;
        await RunGitAsync(Tr.T("SUBMODULE.SWITCHING", ("branch", branch)),
                          repository => repository.SwitchAsync(branch),
                          Tr.T("SUBMODULE.SWITCHED", ("branch", branch)));
    }
}
