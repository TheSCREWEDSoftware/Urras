using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Urras.Core.Accounts;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// One unread notification and the account it came from
public sealed record NotificationEntry(PlatformClient Client, PlatformNotification Notification);

// Unread notifications from every account; it stays open while they are read, opened or marked
public sealed class NotificationsWindow : Window
{
    private const double WINDOW_WIDTH = 860;
    private const double WINDOW_HEIGHT = 600;
    private const double MARGIN = 14;
    private const double ROW_SPACING = 2;

    private static readonly FontFamily CodeFont =
        new FontFamily("Cascadia Mono,Consolas,DejaVu Sans Mono,Liberation Mono,monospace");

    private readonly Func<Task<IReadOnlyList<NotificationEntry>>> _load;
    private readonly Func<NotificationEntry, Task<bool>> _markRead;
    private readonly Action<string> _open;
    private readonly List<NotificationEntry> _entries = new List<NotificationEntry>();
    private readonly ListBox _list = new ListBox { SelectionMode = SelectionMode.Multiple };
    private readonly TextBlock _count = new TextBlock { FontWeight = FontWeight.SemiBold,
                                                        VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _filter = new TextBox { Watermark = Tr.T("NOTIFICATIONS.FILTER"), Width = 300 };
    private readonly Button _openButton = new Button { Content = Tr.T("ACTION.OPEN_BROWSER") };
    private readonly Button _markButton = new Button { Content = Tr.T("ACTION.MARK_READ") };
    private readonly Button _markAllButton = new Button { Content = Tr.T("NOTIFICATIONS.MARK_ALL") };

    // load fetches them, markRead marks one read (false when it failed), open shows a page in the browser
    public NotificationsWindow(Func<Task<IReadOnlyList<NotificationEntry>>> load,
                               Func<NotificationEntry, Task<bool>> markRead, Action<string> open)
    {
        _load = load;
        _markRead = markRead;
        _open = open;
        Title = Tr.T("MAIN.NOTIFICATIONS");
        Width = WINDOW_WIDTH;
        Height = WINDOW_HEIGHT;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeBrushes.Get(ThemeColours.SURFACE);

        _list.ItemTemplate = new FuncDataTemplate<NotificationEntry>((entry, _) => Row(entry));
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.DoubleTapped += async (_, _) => await OpenSelectedAsync();
        _list.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
                await OpenSelectedAsync();
        };
        _filter.TextChanged += (_, _) => ShowEntries();
        _openButton.Click += async (_, _) => await OpenSelectedAsync();
        _markButton.Click += async (_, _) => await MarkAsync(Selected());
        _markAllButton.Click += async (_, _) => await MarkAsync(Shown());
        Button refresh = new Button { Content = Tr.T("MAIN.REFRESH") };
        refresh.Click += async (_, _) => await LoadAsync();
        Button close = new Button { Content = Tr.T("MAIN.CLOSE"), IsCancel = true };
        close.Classes.Add("accent");
        close.Click += (_, _) => Close();

        DockPanel top = new DockPanel { Margin = new Thickness(MARGIN, MARGIN, MARGIN, 8) };
        DockPanel.SetDock(_filter, Dock.Right);
        top.Children.Add(_filter);
        top.Children.Add(_count);

        TextBlock hint = new TextBlock
        {
            Text = Tr.T("NOTIFICATIONS.HINT"),
            Foreground = ThemeBrushes.MutedText,
            Margin = new Thickness(MARGIN, 6, MARGIN, 0)
        };

        StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(_openButton);
        actions.Children.Add(_markButton);
        actions.Children.Add(_markAllButton);
        actions.Children.Add(refresh);
        DockPanel buttons = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(close);
        buttons.Children.Add(actions);
        Border footer = new Border
        {
            Background = ThemeBrushes.Get(ThemeColours.BACKGROUND),
            BorderBrush = ThemeBrushes.Get(ThemeColours.BORDER),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(MARGIN, 10),
            Child = buttons
        };

        DockPanel root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(hint, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(top);
        root.Children.Add(hint);
        _list.Margin = new Thickness(MARGIN, 0);
        root.Children.Add(_list);
        Content = root;
        Opened += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _count.Text = Tr.T("NOTIFICATIONS.LOADING");
        _entries.Clear();
        _entries.AddRange((await _load()).OrderByDescending(entry => entry.Notification.Updated));
        ShowEntries();
    }

    private void ShowEntries()
    {
        _list.ItemsSource = Shown();
        _count.Text = _entries.Count == 0
            ? Tr.T("PULLS.NOTHING_NEW")
            : Tr.Count("NOTIFICATIONS.UNREAD", _entries.Count);
        if (_list.ItemCount > 0)
            _list.SelectedIndex = 0;
        UpdateButtons();
    }

    // Every word typed has to be in the repository, the title, the kind or the reason
    private List<NotificationEntry> Shown()
    {
        string[] words = (_filter.Text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return _entries.Where(entry => words.All(word => Searchable(entry.Notification)
                                                     .Contains(word, StringComparison.CurrentCultureIgnoreCase)))
                       .ToList();
    }

    private static string Searchable(PlatformNotification notification)
    {
        return notification.Repository + " " + notification.Title + " " + notification.KindText + " " +
               notification.ReasonText;
    }

    private List<NotificationEntry> Selected()
    {
        return _list.SelectedItems?.OfType<NotificationEntry>().ToList() ?? new List<NotificationEntry>();
    }

    private void UpdateButtons()
    {
        List<NotificationEntry> selected = Selected();
        _openButton.IsEnabled = selected.Any(entry => entry.Notification.Url != null);
        _markButton.IsEnabled = selected.Count > 0;
        _markAllButton.IsEnabled = _list.ItemCount > 0;
    }

    // Opening one on the website reads it there, so it is marked read here too
    private async Task OpenSelectedAsync()
    {
        List<NotificationEntry> selected = Selected();
        foreach (NotificationEntry entry in selected)
        {
            if (entry.Notification.Url != null)
                _open(entry.Notification.Url);
        }

        await MarkAsync(selected);
    }

    private async Task MarkAsync(List<NotificationEntry> entries)
    {
        foreach (NotificationEntry entry in entries)
        {
            if (await _markRead(entry))
                _entries.Remove(entry);
        }

        ShowEntries();
    }

    // Like the website: what it is, where, its number, why and when, dimmed; then the title
    private static Control Row(NotificationEntry? entry)
    {
        // A list recycling its rows can ask for a row with no item
        if (entry == null)
            return new Panel();

        PlatformNotification notification = entry.Notification;
        StackPanel details = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        details.Children.Add(new Border
        {
            Background = ThemeBrushes.Get(ThemeColours.BADGE),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 0),
            Child = new TextBlock { Text = notification.KindText, FontSize = 11,
                                    VerticalAlignment = VerticalAlignment.Center }
        });
        List<string> parts = new List<string> { notification.Repository + Number(notification.Url) };
        if (notification.ReasonText.Length > 0)
            parts.Add(notification.ReasonText);
        if (notification.Updated is { } updated)
            parts.Add(RelativeTime.Describe(updated, DateTimeOffset.Now));
        details.Children.Add(new TextBlock
        {
            Text = string.Join("  ·  ", parts.Where(part => part.Length > 0)),
            Foreground = ThemeBrushes.MutedText,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        TextBlock title = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        AddTitle(title, notification.Title);
        ToolTip.SetTip(title, notification.Title);

        StackPanel row = new StackPanel { Spacing = ROW_SPACING, Margin = new Thickness(0, 3) };
        row.Children.Add(details);
        row.Children.Add(title);
        return row;
    }

    // " #518" from a page such as .../issues/518 or .../pull/518; empty for releases and the like
    private static string Number(string? url)
    {
        string last = url?.TrimEnd('/').Split('/')[^1] ?? string.Empty;
        return last.Length > 0 && last.All(char.IsDigit) ? " #" + last : string.Empty;
    }

    // Titles are Markdown on the website: `code` shows in a code font on a faint background, like there
    private static void AddTitle(TextBlock title, string text)
    {
        string[] pieces = text.Split('`');
        // An odd backtick has no partner, so the text is shown as it is
        if (pieces.Length % 2 == 0)
        {
            title.Text = text;
            return;
        }

        for (int i = 0; i < pieces.Length; ++i)
        {
            if (pieces[i].Length == 0)
                continue;
            title.Inlines!.Add(i % 2 == 0
                ? new Run(pieces[i])
                : new Run(pieces[i])
                {
                    FontFamily = CodeFont,
                    FontWeight = FontWeight.Normal,
                    Background = ThemeBrushes.Get(ThemeColours.BADGE)
                });
        }
    }
}
