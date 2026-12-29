using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Urras.Core.Git;
using Urras.Core.Settings;

namespace Urras.App;

// What to do with each missing repository: point it at a found folder, take it off the list, or make it again
public sealed record MissingScanResult(Dictionary<string, string> Moves, List<string> Removes,
                                       List<string> Recreates);

// Looks through the drives for missing repositories, like Battle.net's Scan for Games, and says what it found
public sealed class MissingScanWindow : Window
{
    private const double WINDOW_WIDTH = 640;
    private const double LIST_HEIGHT = 560;
    private const double MEGABYTE = 1024d * 1024;
    private const double GIGABYTE = MEGABYTE * 1024;
    private const double TERABYTE = GIGABYTE * 1024;

    private static IBrush MutedBrush => ThemeBrushes.MutedText;

    private readonly AppSettings _settings;
    private readonly IReadOnlyList<string> _missing;
    private readonly IReadOnlyDictionary<string, string> _addresses;
    private readonly StackPanel _places = new StackPanel { Spacing = 4 };
    private readonly List<(CheckBox Box, string Path)> _placeBoxes = new List<(CheckBox, string)>();
    private readonly CheckBox _onStart = new CheckBox { Content = "Scan in the background each time Urras starts" };
    private readonly ContentControl _body = new ContentControl();
    private readonly StackPanel _buttons = new StackPanel
    {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = HorizontalAlignment.Right,
        Spacing = 8,
        Margin = new Thickness(0, 12, 0, 0)
    };
    private readonly Dictionary<string, Func<string?>> _choices = new Dictionary<string, Func<string?>>();
    private readonly Dictionary<string, ComboBox> _notFound = new Dictionary<string, ComboBox>();
    private CancellationTokenSource? _scan;

    public MissingScanWindow(AppSettings settings, IReadOnlyList<string> missing,
                             IReadOnlyDictionary<string, string> addresses, List<MissingMatch>? found = null)
    {
        _settings = settings;
        _missing = missing;
        _addresses = addresses;
        Title = "Find missing repositories";
        Width = WINDOW_WIDTH;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _onStart.IsChecked = settings.ScanForMissingOnStart;
        ToolTip.SetTip(_onStart, "Urras looks quietly after it opens and only asks when it finds something");

        StackPanel root = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
        root.Children.Add(_body);
        root.Children.Add(_buttons);
        Content = root;
        Closing += (_, _) => _scan?.Cancel();
        if (found != null)
            ShowResults(found);
        else
            ShowPlaces();
    }

    // The drives and added folders, each ticked unless it was left out last time
    private void ShowPlaces()
    {
        _placeBoxes.Clear();
        _places.Children.Clear();
        foreach (ScanPlace place in RepositoryScan.Places())
            AddPlace(place.Path, place.Label, Space(place));
        foreach (string folder in _settings.ScanExtraFolders.Where(Directory.Exists))
            AddPlace(folder, folder, "added folder");

        Button addFolder = new Button { Content = "Add a folder…" };
        ToolTip.SetTip(addFolder, "A folder to look through too, such as a network share");
        addFolder.Click += async (_, _) => await AddFolderAsync();
        StackPanel page = new StackPanel { Spacing = 8 };
        page.Children.Add(Heading(Count(_missing.Count, "repository", "repositories") +
                                  " in the list can't be found"));
        page.Children.Add(Hint("Urras looks near your other repositories first, then through these drives, by " +
                               "folder name and by remote. When one turns up somewhere new, the others moved the " +
                               "same way are checked at once. Each one found is shown so you can pick the right one."));
        page.Children.Add(_places);
        page.Children.Add(addFolder);
        page.Children.Add(_onStart);
        _body.Content = page;

        Button scan = new Button { Content = "Scan", IsDefault = true, Classes = { "accent" } };
        scan.Click += async (_, _) => await ScanAsync(false);
        SetButtons(scan, CancelButton());
    }

    private void AddPlace(string path, string label, string detail)
    {
        CheckBox box = new CheckBox
        {
            IsChecked = !_settings.ScanSkippedDrives.Contains(path, StringComparer.OrdinalIgnoreCase)
        };
        StackPanel text = new StackPanel();
        text.Children.Add(new TextBlock { Text = label, FontWeight = FontWeight.SemiBold });
        text.Children.Add(new TextBlock { Text = detail, Foreground = MutedBrush, FontSize = 11 });
        box.Content = text;
        _places.Children.Add(box);
        _placeBoxes.Add((box, path));
    }

    private async Task AddFolderAsync()
    {
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = "Choose a folder to look through", AllowMultiple = false });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } folder ||
            _placeBoxes.Any(place => string.Equals(place.Path, folder, StringComparison.OrdinalIgnoreCase)))
            return;
        _settings.ScanExtraFolders.Add(folder);
        AddPlace(folder, folder, "added folder");
    }

    // thorough: every ticked drive to the end, not stopping once each has a good match
    private async Task ScanAsync(bool thorough)
    {
        RememberPlaces();
        List<string> roots = _placeBoxes.Where(place => place.Box.IsChecked == true).Select(place => place.Path)
                                        .ToList();
        if (roots.Count == 0)
            return;

        TextBlock stage = Hint(string.Empty);
        TextBlock where = Hint(string.Empty);
        ProgressBar bar = new ProgressBar { Minimum = 0, Maximum = _missing.Count };
        StackPanel page = new StackPanel { Spacing = 8 };
        page.Children.Add(Heading("Looking for " + Count(_missing.Count, "repository", "repositories") + "…"));
        page.Children.Add(bar);
        page.Children.Add(stage);
        page.Children.Add(where);
        _body.Content = page;
        Button stop = new Button { Content = "Stop" };
        stop.Click += (_, _) => _scan?.Cancel();
        SetButtons(stop);

        _scan = new CancellationTokenSource();
        CancellationToken cancellation = _scan.Token;
        Progress<ScanProgress> progress = new Progress<ScanProgress>(report =>
        {
            bar.Value = report.Matched;
            stage.Text = (report.Drives ? "Looking through the drives" : "Looking near your other repositories") +
                         " · found " + report.Matched + " of " + _missing.Count + " so far";
            where.Text = report.Folder;
        });
        List<string> known = _settings.Repositories.Where(Directory.Exists).ToList();
        ScanResult result = await Task.Run(() => RepositoryScan.Search(_missing, _addresses, known, roots, thorough,
                                                                         progress, cancellation));
        if (!IsVisible)
            return;
        ShowResults(result.Matches, result.Early);
    }

    // Each repository with the folders that may be it; the ones nothing was found for can be removed or made again
    private void ShowResults(List<MissingMatch> matches, bool early = false)
    {
        _choices.Clear();
        _notFound.Clear();
        StackPanel page = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 14, 0) };
        List<MissingMatch> found = matches.Where(match => match.Candidates.Count > 0).ToList();
        List<MissingMatch> lost = matches.Where(match => match.Candidates.Count == 0).ToList();
        if (found.Count > 0)
        {
            page.Children.Add(Heading("Found " + Count(found.Count, "repository", "repositories")));
            foreach (MissingMatch match in found)
                page.Children.Add(FoundCard(match));
        }

        if (lost.Count > 0)
            page.Children.Add(NotFoundPart(lost));
        if (early)
            page.Children.Add(Hint("The search stopped once each one had a match by name and remote. Look " +
                                   "everywhere goes through the rest of the drives too, for other copies."));
        _body.Content = new ScrollViewer { Content = page, MaxHeight = LIST_HEIGHT };

        Button apply = new Button { Content = "Apply", IsDefault = true, Classes = { "accent" } };
        apply.Click += (_, _) => Close(Result());
        Button again = new Button { Content = early ? "Look everywhere" : "Scan again" };
        again.Click += async (_, _) =>
        {
            if (early)
                await ScanAsync(true);
            else
                ShowPlaces();
        };
        SetButtons(apply, again, CancelButton());
    }

    private Control FoundCard(MissingMatch match)
    {
        StackPanel card = new StackPanel { Spacing = 4 };
        card.Children.Add(new TextBlock { Text = FolderName(match.Missing), FontWeight = FontWeight.SemiBold });
        card.Children.Add(Hint("Was at " + match.Missing));
        string group = "missing-" + match.Missing;
        List<(RadioButton Button, string? Path)> options = new List<(RadioButton, string?)>();
        foreach (FoundRepository candidate in match.Candidates)
        {
            StackPanel text = new StackPanel();
            text.Children.Add(new TextBlock { Text = candidate.Path });
            if (candidate.Origin != null)
                text.Children.Add(new TextBlock { Text = candidate.Origin, Foreground = MutedBrush, FontSize = 11 });
            options.Add((new RadioButton { GroupName = group, Content = text, IsChecked = options.Count == 0 },
                         candidate.Path));
        }

        options.Add((new RadioButton { GroupName = group, Content = "Leave it missing" }, null));
        foreach ((RadioButton button, _) in options)
            card.Children.Add(button);
        _choices[match.Missing] = () => options.FirstOrDefault(option => option.Button.IsChecked == true).Path;
        return Card(card);
    }

    private Control NotFoundPart(List<MissingMatch> lost)
    {
        StackPanel part = new StackPanel { Spacing = 6 };
        part.Children.Add(Heading("No repositories were found for:"));
        foreach (MissingMatch match in lost)
        {
            ComboBox action = new ComboBox
            {
                ItemsSource = new[] { "Leave it in the list", "Remove it from the list", "Re-create it locally" },
                SelectedIndex = 0,
                Width = 210
            };
            _notFound[match.Missing] = action;
            StackPanel text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = "• " + FolderName(match.Missing),
                FontWeight = FontWeight.SemiBold
            });
            text.Children.Add(Hint(match.Missing));
            DockPanel row = new DockPanel();
            DockPanel.SetDock(action, Dock.Right);
            row.Children.Add(action);
            row.Children.Add(text);
            part.Children.Add(row);
        }

        Button removeAll = new Button { Content = "Remove all" };
        removeAll.Click += (_, _) => SetAll(1);
        Button recreateAll = new Button { Content = "Re-create all" };
        recreateAll.Click += (_, _) => SetAll(2);
        part.Children.Add(Hint("Remove them from the list, or re-create them locally?"));
        part.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                                           Children = { removeAll, recreateAll } });
        part.Children.Add(new TextBlock
        {
            Text = "Re-creating clones it again when Urras knows its remote, or makes an empty repository at the " +
                   "old path. It doesn't bring back the files that were in the folder.",
            Foreground = ThemeBrushes.Warning,
            TextWrapping = TextWrapping.Wrap
        });
        return Card(part);
    }

    private void SetAll(int index)
    {
        foreach (ComboBox action in _notFound.Values)
            action.SelectedIndex = index;
    }

    private MissingScanResult Result()
    {
        _settings.ScanForMissingOnStart = _onStart.IsChecked == true;
        Dictionary<string, string> moves = new Dictionary<string, string>();
        foreach ((string missing, Func<string?> choice) in _choices)
        {
            if (choice() is { } path && !moves.ContainsValue(path))
                moves[missing] = path;
        }

        return new MissingScanResult(moves,
                                     _notFound.Where(entry => entry.Value.SelectedIndex == 1).Select(entry => entry.Key)
                                              .ToList(),
                                     _notFound.Where(entry => entry.Value.SelectedIndex == 2).Select(entry => entry.Key)
                                              .ToList());
    }

    // Drives left unticked stay unticked next time; new drives come ticked
    private void RememberPlaces()
    {
        _settings.ScanForMissingOnStart = _onStart.IsChecked == true;
        _settings.ScanSkippedDrives = _placeBoxes.Where(place => place.Box.IsChecked != true)
                                                 .Select(place => place.Path).ToList();
    }

    private Button CancelButton()
    {
        Button cancel = new Button { Content = "Cancel", IsCancel = true };
        cancel.Click += (_, _) =>
        {
            _settings.ScanForMissingOnStart = _onStart.IsChecked == true;
            Close(null);
        };
        return cancel;
    }

    private void SetButtons(params Button[] buttons)
    {
        _buttons.Children.Clear();
        foreach (Button button in buttons)
            _buttons.Children.Add(button);
    }

    // "84 GB free of 930.5 GB"
    private static string Space(ScanPlace place)
    {
        if (place.TotalBytes <= 0)
            return string.Empty;
        return Gigabytes(place.FreeBytes) + " free of " + Gigabytes(place.TotalBytes);
    }

    private static string Gigabytes(long bytes)
    {
        if (bytes >= TERABYTE)
            return (bytes / TERABYTE).ToString("0.#", CultureInfo.CurrentCulture) + " TB";
        if (bytes < GIGABYTE)
            return (bytes / MEGABYTE).ToString("0", CultureInfo.CurrentCulture) + " MB";
        return (bytes / GIGABYTE).ToString("0.#", CultureInfo.CurrentCulture) + " GB";
    }

    private static string Count(int count, string one, string many)
    {
        return count + " " + (count == 1 ? one : many);
    }

    private static string FolderName(string path)
    {
        return Path.GetFileName(path.TrimEnd('/', '\\'));
    }

    private static TextBlock Heading(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
    }

    private static TextBlock Hint(string text)
    {
        return new TextBlock { Text = text, Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap };
    }

    private static Border Card(Control content)
    {
        return new Border
        {
            Child = content,
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = ThemeBrushes.Divider
        };
    }
}
