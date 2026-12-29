using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// Resolves a conflicted file one conflict at a time; closes with true when the file should be saved
public sealed class ConflictWindow : Window
{
    private const double WINDOW_WIDTH = 1100;
    private const double WINDOW_HEIGHT = 760;
    private const int CONTEXT_LINES = 3;

    private static readonly FontFamily MonoFont =
        new FontFamily("Cascadia Mono,Consolas,DejaVu Sans Mono,Liberation Mono,monospace");
    private static readonly IBrush OursBrush = Brush("#26539BF5");
    private static readonly IBrush TheirsBrush = Brush("#26F0883E");
    private static readonly IBrush ResultBrush = Brush("#1A57AB5A");
    private static readonly IBrush UnresolvedBrush = Brush("#26E5534B");
    private static readonly IBrush MutedBrush = Brush("#8B949E");
    private static IBrush FrameBrush => ThemeBrushes.Divider;

    private readonly ConflictFile _file;
    private readonly Func<ConflictBlock, Task<string?>>? _suggest;
    private readonly string _oursName;
    private readonly string _theirsName;
    private readonly string _oursShort;
    private readonly string _theirsShort;
    private readonly StackPanel _blocks = new StackPanel { Spacing = 10 };
    private readonly TextBlock _progress = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _save = new Button { Content = Tr.T("CONFLICT.SAVE_MARK_RESOLVED"), IsDefault = true };

    // suggest asks the AI assistant for a conflict's result; null when the assistant is off
    public ConflictWindow(string path, ConflictFile file, bool rebase,
                          Func<ConflictBlock, Task<string?>>? suggest = null)
    {
        _file = file;
        _suggest = suggest;
        Title = Tr.T("CONFLICT.RESOLVE_CONFLICTS", ("path", path));
        Width = WINDOW_WIDTH;
        Height = WINDOW_HEIGHT;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // In a rebase git's "ours" is the branch being rebased onto, and "theirs" is your commit
        _oursName = Tr.T(rebase ? "CONFLICT.REBASING_ONTO" : "CONFLICT.CURRENT_BRANCH") + Suffix(file.OursLabel);
        _theirsName = Tr.T(rebase ? "CONFLICT.YOUR_COMMIT" : "CONFLICT.INCOMING") + Suffix(file.TheirsLabel);
        _oursShort = Tr.T(rebase ? "CONFLICT.BASE_SHORT" : "CONFLICT.CURRENT_SHORT");
        _theirsShort = Tr.T(rebase ? "CONFLICT.YOUR_COMMIT_SHORT" : "CONFLICT.INCOMING_SHORT");

        Button allOurs = new Button
        {
            Content = Tr.T(rebase ? "CONFLICT.USE_BASE_FOR_ALL" : "CONFLICT.USE_CURRENT_FOR_ALL")
        };
        Button allTheirs = new Button
        {
            Content = Tr.T(rebase ? "CONFLICT.USE_YOURS_FOR_ALL" : "CONFLICT.USE_INCOMING_FOR_ALL")
        };
        Button cancel = new Button { Content = Tr.T("COMMON.CANCEL"), IsCancel = true };
        allOurs.Click += (_, _) => ChooseAll(ConflictChoice.Ours);
        allTheirs.Click += (_, _) => ChooseAll(ConflictChoice.Theirs);
        Button wholeFile = new Button { Content = Tr.T("CONFLICT.EDIT_WHOLE_FILE") };
        wholeFile.Click += async (_, _) => await EditWholeFileAsync();
        _save.Click += (_, _) => Close(true);
        cancel.Click += (_, _) => Close(false);

        StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        left.Children.Add(allOurs);
        left.Children.Add(allTheirs);
        left.Children.Add(wholeFile);
        left.Children.Add(_progress);
        StackPanel right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        right.Children.Add(_save);
        right.Children.Add(cancel);
        DockPanel footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(right, Dock.Right);
        footer.Children.Add(right);
        footer.Children.Add(left);

        DockPanel root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = _blocks });
        Content = root;
        Rebuild();
    }

    private static string Suffix(string label)
    {
        return label.Length == 0 ? string.Empty : " (" + label + ")";
    }

    private void ChooseAll(ConflictChoice choice)
    {
        _file.ChooseAll(choice);
        Rebuild();
    }

    private void Rebuild()
    {
        _blocks.Children.Clear();
        int total = _file.Conflicts.Count();
        int number = 0;
        for (int i = 0; i < _file.Blocks.Count; ++i)
        {
            ConflictBlock block = _file.Blocks[i];
            if (block.IsConflict)
                _blocks.Children.Add(ConflictView(block, ++number, total));
            else
                _blocks.Children.Add(CommonView(block.Common!, i == 0, i == _file.Blocks.Count - 1));
        }

        int resolved = _file.Conflicts.Count(block => block.Choice != ConflictChoice.Unresolved);
        _progress.Text = Tr.T("CONFLICT.PROGRESS", ("resolved", resolved), ("total", total));
        _save.IsEnabled = _file.IsResolved;
    }

    // Lines around the conflicts; long stretches are shortened to a few lines next to each conflict
    private static Control CommonView(List<string> lines, bool first, bool last)
    {
        List<string> shown = lines;
        int before = first ? 0 : CONTEXT_LINES;
        int after = last ? 0 : CONTEXT_LINES;
        if (lines.Count > before + after + 1)
        {
            shown = lines.Take(before).ToList();
            shown.Add(Tr.T("CONFLICT.UNCHANGED_LINES", ("count", lines.Count - before - after)));
            shown.AddRange(lines.Skip(lines.Count - after));
        }

        TextBlock text = Code(shown);
        text.Foreground = MutedBrush;
        return text;
    }

    private Control ConflictView(ConflictBlock block, int number, int total)
    {
        StackPanel choices = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        choices.Children.Add(new TextBlock
        {
            Text = Tr.T("CONFLICT.CONFLICT", ("number", number), ("total", total)),
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        AddChoice(choices, block, ConflictChoice.Ours, Tr.T("CONFLICT.USE", ("side", _oursShort)));
        AddChoice(choices, block, ConflictChoice.Theirs, Tr.T("CONFLICT.USE", ("side", _theirsShort)));
        AddChoice(choices, block, ConflictChoice.OursThenTheirs, Tr.T("CONFLICT.BOTH_FIRST", ("side", _oursShort)));
        AddChoice(choices, block, ConflictChoice.TheirsThenOurs, Tr.T("CONFLICT.BOTH_FIRST", ("side", _theirsShort)));
        if (_suggest != null)
        {
            Button ask = new Button { Content = Tr.T("CONFLICT.SUGGEST_AI"), Padding = new Thickness(8, 2) };
            ask.Click += async (_, _) =>
            {
                ask.IsEnabled = false;
                ask.Content = Tr.T("CONFLICT.ASKING");
                string? answer = await _suggest(block);
                if (answer != null)
                    block.SetCustom(answer, _file.UsesCrlf);
                Rebuild();
            };
            choices.Children.Add(ask);
        }

        if (block.Choice != ConflictChoice.Unresolved)
            AddChoice(choices, block, ConflictChoice.Unresolved, Tr.T("CONFLICT.UNDO"));

        Grid sides = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
        Control ours = Side(_oursName, block.Ours!, OursBrush, block.Choice is ConflictChoice.Ours
                                                                   or ConflictChoice.OursThenTheirs
                                                                   or ConflictChoice.TheirsThenOurs);
        Control theirs = Side(_theirsName, block.Theirs!, TheirsBrush, block.Choice is ConflictChoice.Theirs
                                                                           or ConflictChoice.OursThenTheirs
                                                                           or ConflictChoice.TheirsThenOurs);
        Grid.SetColumn(theirs, 2);
        sides.Children.Add(ours);
        sides.Children.Add(theirs);

        Control resultView = ResultEditor(block);

        StackPanel panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(choices);
        panel.Children.Add(sides);
        panel.Children.Add(resultView);
        return new Border
        {
            BorderBrush = FrameBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8),
            Child = panel
        };
    }

    // The result can be edited directly; typing makes it a hand-written resolution
    private Control ResultEditor(ConflictBlock block)
    {
        bool resolved = block.Choice != ConflictChoice.Unresolved;
        TextBox editor = new TextBox
        {
            Text = string.Join('\n', block.ResolvedLines.Select(line => line.TrimEnd('\r'))),
            Watermark = Tr.T("CONFLICT.CHOOSE_SIDE_ABOVE_TYPE"),
            AcceptsReturn = true,
            FontFamily = MonoFont,
            Background = resolved ? ResultBrush : UnresolvedBrush,
            TextWrapping = TextWrapping.NoWrap
        };
        editor.LostFocus += (_, _) =>
        {
            string text = editor.Text ?? string.Empty;
            string current = string.Join('\n', block.ResolvedLines.Select(line => line.TrimEnd('\r')));
            if (text == current || (text.Length == 0 && block.Choice == ConflictChoice.Unresolved))
                return;

            block.SetCustom(text, _file.UsesCrlf);
            Rebuild();
        };

        StackPanel panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = Tr.T("CONFLICT.RESULT") +
                   (block.Choice == ConflictChoice.Custom ? Tr.T("CONFLICT.WRITTEN_HAND") : string.Empty),
            Foreground = MutedBrush,
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 2)
        });
        panel.Children.Add(editor);
        return panel;
    }

    // The whole file as text, markers included, for resolving it freely in one place
    private async Task EditWholeFileAsync()
    {
        string? text = await Dialogs.EditTextAsync(this, Tr.T("CONFLICT.EDIT_WHOLE_FILE_2"), _file.Render());
        if (text == null)
            return;

        if (ConflictFile.HasMarkers(text))
        {
            await Dialogs.ShowTextAsync(this, Tr.T("CONFLICT.CONFLICT_MARKERS_LEFT"),
                                        Tr.T("CONFLICT.REMOVE_MARKERS"));
            return;
        }

        WholeFileText = text;
        Close(true);
    }

    // Set when the whole file was edited by hand; the main window saves it instead of the per-conflict choices
    public string? WholeFileText { get; private set; }

    private void AddChoice(StackPanel panel, ConflictBlock block, ConflictChoice choice, string text)
    {
        Button button = new Button { Content = text, Padding = new Thickness(8, 2) };
        if (block.Choice == choice && choice != ConflictChoice.Unresolved)
            button.Classes.Add("accent");
        button.Click += (_, _) =>
        {
            block.Choice = choice;
            Rebuild();
        };
        panel.Children.Add(button);
    }

    private static Control Side(string title, List<string> lines, IBrush background, bool chosen)
    {
        StackPanel panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = title + (chosen ? Tr.T("CONFLICT.KEPT") : string.Empty),
            Foreground = MutedBrush,
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 2)
        });
        TextBlock code = Code(lines.Count == 0 ? new List<string> { Tr.T("CONFLICT.NOTHING") } : lines);
        panel.Children.Add(new Border { Background = background, Padding = new Thickness(6, 4), Child = code });
        return panel;
    }

    private static TextBlock Code(IEnumerable<string> lines)
    {
        return new TextBlock
        {
            Text = string.Join('\n', lines.Select(line => line.TrimEnd('\r').Replace("\t", "    "))),
            FontFamily = MonoFont,
            TextWrapping = TextWrapping.NoWrap
        };
    }

    private static IBrush Brush(string colour)
    {
        return new SolidColorBrush(Color.Parse(colour));
    }
}
