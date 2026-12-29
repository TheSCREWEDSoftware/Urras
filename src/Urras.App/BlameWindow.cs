using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;
using Urras.Core.Syntax;

namespace Urras.App;

// Who last changed each line of a file; double-click a line to see its commit
public sealed class BlameWindow : Window
{
    private const double WINDOW_WIDTH = 1100;
    private const double WINDOW_HEIGHT = 720;

    // Every other commit's lines are shaded, visible in dark and light themes alike
    private static IBrush ShadedBrush => ThemeBrushes.Get(ThemeColours.DIFF_EMPTY_SIDE);
    private static IBrush MutedBrush => ThemeBrushes.MutedText;
    private static readonly FontFamily MonoFont =
        new FontFamily("Cascadia Mono,Consolas,DejaVu Sans Mono,Liberation Mono,monospace");

    public BlameWindow(string title, string path, IReadOnlyList<BlameLine> lines)
    {
        Title = title;
        Width = WINDOW_WIDTH;
        Height = WINDOW_HEIGHT;

        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // A window beside Urras, not a dialog: Escape closes it as the full-screen views do
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape)
                Close();
        };

        ListBox list = new ListBox
        {
            ItemsSource = Rows(lines, null),
            ItemTemplate = new FuncDataTemplate<BlameRow>(Row),
            Classes = { "code" }
        };
        _ = ColourAsync(list, path, lines);
        list.DoubleTapped += (_, _) =>
        {
            if (list.SelectedItem is BlameRow { Line.IsUncommitted: false } row)
                CommitRequested?.Invoke(row.Line.Hash);
        };

        TextBlock help = new TextBlock
        {
            Text = Tr.T("BLAME.DOUBLE_CLICK_LINE_SHOW"),
            Opacity = 0.6,
            Margin = new Thickness(10, 6)
        };
        DockPanel root = new DockPanel();
        DockPanel.SetDock(help, Dock.Bottom);
        root.Children.Add(help);
        root.Children.Add(list);
        Content = root;
    }

    public event Action<string>? CommitRequested;

    // A line, the commit's details on the first line of each run of lines it last changed, as GitHub shows them
    private sealed record BlameRow(BlameLine Line, bool First, IReadOnlyList<TextSegment> Segments);

    private static List<BlameRow> Rows(IReadOnlyList<BlameLine> lines, List<SyntaxColour[]>? colours)
    {
        return lines.Select((line, index) => new BlameRow(
                                line, index == 0 || lines[index - 1].Hash != line.Hash,
                                FileViewWindow.Segments(line.Text, colours?[index]))).ToList();
    }

    // The code shows at once in plain text, then in colour once the file's grammar has been through it
    private static async Task ColourAsync(ListBox list, string path, IReadOnlyList<BlameLine> lines)
    {
        List<string> texts = lines.Select(line => line.Text).ToList();
        List<SyntaxColour[]>? colours = await Task.Run(() => CodeColourer.For(path)?.ColourLines(texts));
        if (colours != null)
            list.ItemsSource = Rows(lines, colours);
    }

    private static Control Row(BlameRow? row, INameScope scope)
    {
        // A list recycling its rows can ask for a row with no item
        if (row == null)
            return new Panel();

        BlameLine line = row.Line;
        Grid grid = new Grid { ColumnDefinitions = new ColumnDefinitions("80,150,90,50,*") };
        if (row.First)
        {
            Add(grid, 0, line.IsUncommitted ? Tr.T("BLAME.NOT_COMMITTED") : line.ShortHash, MutedBrush, true);
            Add(grid, 1, line.IsUncommitted ? string.Empty : line.Author, MutedBrush, false);
            Add(grid, 2, line.IsUncommitted ? string.Empty : line.DateText, MutedBrush, false);
        }

        TextBlock number = Add(grid, 3, line.Number.ToString(), MutedBrush, true);
        number.TextAlignment = TextAlignment.Right;
        number.Margin = new Thickness(0, 0, 10, 0);
        SegmentedTextBlock code = new SegmentedTextBlock
        {
            Segments = row.Segments,
            FontFamily = MonoFont,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(code, 4);
        grid.Children.Add(code);
        ToolTip.SetTip(grid, line.IsUncommitted ? Tr.T("BLAME.NOT_COMMITTED_2") : line.Summary);

        // Each commit's run of lines is shaded in turn and starts with a thin line, so the runs stand apart
        return new Border
        {
            Background = line.IsShaded ? ShadedBrush : null,
            BorderBrush = row.First ? ThemeBrushes.Get(ThemeColours.BORDER) : null,
            BorderThickness = new Thickness(0, row.First ? 1 : 0, 0, 0),
            Padding = new Thickness(0, 1),
            Child = grid
        };
    }

    private static TextBlock Add(Grid grid, int column, string text, IBrush? foreground, bool mono)
    {
        TextBlock block = new TextBlock
        {
            Text = text,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (foreground != null)
            block.Foreground = foreground;
        if (mono)
            block.FontFamily = MonoFont;

        Grid.SetColumn(block, column);
        grid.Children.Add(block);
        return block;
    }
}
