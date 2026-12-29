using System.Net;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Urras.Core.Accounts;
using Urras.Core.Settings;
using Xunit;

namespace Urras.App.Tests;

// The windows added with the File menu, themes and the unsaved-changes question
public sealed class NewWindowTests
{
    // GitHub's template lists, answered without the network
    private sealed class FakeTemplates : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
                                                               CancellationToken cancellationToken)
        {
            string body = request.RequestUri!.AbsolutePath == "/licenses"
                ? "[{\"key\":\"mit\",\"name\":\"MIT License\"}]"
                : "[\"C++\",\"Node\"]";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    // GitHub's organisations and a new repository, answered without the network
    private sealed class FakeGitHub : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
                                                               CancellationToken cancellationToken)
        {
            string body = request.Method == HttpMethod.Post
                ? "{\"full_name\":\"ryan/B_Forlorn-Hope---Complete\",\"clone_url\":" +
                  "\"https://github.com/ryan/B_Forlorn-Hope---Complete.git\",\"private\":true}"
                : "[{\"id\":1,\"login\":\"Phantom-Sonar\"}]";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    private static bool Shows(Window window, string text)
    {
        return window.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == text);
    }

    private static Window Owner()
    {
        Window owner = new Window();
        owner.Show();
        Ui.Pump();
        return owner;
    }

    [AvaloniaFact]
    public void CreateRepositoryOpensWithGitHubsTemplates()
    {
        Window owner = Owner();
        CreateRepositoryWindow window = new CreateRepositoryWindow(new HttpClient(new FakeTemplates()),
                                                                   Path.GetTempPath());
        Task<object?> task = window.ShowDialog<object?>(owner);
        Ui.Pump(() => Ui.Find<ComboBox>(window).ItemCount > 1);
        Assert.Equal(3, Ui.Find<ComboBox>(window).ItemCount);
        Assert.False(Ui.Find<Button>(window, button => button.Content as string == "Create repository").IsEnabled);
        window.Close();
        Ui.Pump(() => task.IsCompleted);
        owner.Close();
    }

    // Like GitHub Desktop's: the organisations listed, the name the site will use shown, and Publish makes it
    [AvaloniaFact]
    public void PublishRepositoryListsOrganisationsAndPublishes()
    {
        Window owner = Owner();
        Account account = new Account
        {
            Kind = AccountKind.GitHub, ApiUrl = GitHubClient.GITHUB_API, Username = "ryan"
        };
        GitHubClient client = new GitHubClient(new HttpClient(new FakeGitHub()), "t");
        PublishRepositoryWindow window = new PublishRepositoryWindow(
            new List<(Account Account, PlatformClient Client)> { (account, client) }, "B_Forlorn Hope - Complete",
            (_, _) => Task.FromResult<PlatformClient?>(null));
        Task<PlatformRepository?> task = window.ShowDialog<PlatformRepository?>(owner);
        Ui.Pump(() => Ui.Find<ComboBox>(window, combo => combo.IsVisible).ItemCount > 1);
        Assert.Equal(2, Ui.Find<ComboBox>(window, combo => combo.IsVisible).ItemCount);
        const string RENAMED = "Will be published as B_Forlorn-Hope---Complete";
        Assert.NotNull(Ui.Find<TextBlock>(window, text => text.Text == RENAMED));

        Ui.Find<Button>(window, button => button.Content as string == "Publish repository")
          .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Ui.Pump(() => task.IsCompleted);
        Assert.Equal("https://github.com/ryan/B_Forlorn-Hope---Complete.git", task.Result?.CloneUrl);
        owner.Close();
    }

    // The release notes list every release with its kind badges; a required one offers Update now and Later
    [AvaloniaFact]
    public void ReleaseNotesShowAndAskForARequiredUpdate()
    {
        Window owner = Owner();
        List<Release> releases = UpdateCheck.Read("""
            [{"tag_name": "v9.1.0", "html_url": "https://x/v9.1.0", "published_at": "2026-12-20T10:00:00Z",
              "body": "Mandatory: yes\nFixed: A crash (#9)"},
             {"tag_name": "v0.1.0", "html_url": "https://x/v0.1.0", "body": "Added: Tabs"}]
            """);
        Ui.OpenAndClose(owner, () => new ReleaseNotesWindow("0.1.0", releases, DateTimeOffset.Now, false, _ => { })
                                     .ShowDialog<UpdateChoice>(owner));

        ReleaseNotesWindow required = new ReleaseNotesWindow("0.1.0", releases, null, true, _ => { });
        Task<UpdateChoice> task = required.ShowDialog<UpdateChoice>(owner);
        Ui.Pump(() => Shows(required, "Urras 9.1.0 is required"));
        Assert.True(Shows(required, "Fixed") && Shows(required, "#9"), "the notes show with their badge and link");
        Ui.Find<Button>(required, button => button.Content as string == "Later")
          .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Ui.Pump(() => task.IsCompleted);
        Assert.Equal(UpdateChoice.Later, task.Result);
        owner.Close();
    }

    // Notifications show their kind, reason and time, and marking one read takes it off without closing
    [AvaloniaFact]
    public void NotificationsStayOpenWhileMarkingRead()
    {
        Window owner = Owner();
        GitHubClient client = new GitHubClient(new HttpClient(new FakeGitHub()), "t");
        List<NotificationEntry> entries = new List<NotificationEntry>
        {
            new NotificationEntry(client, new PlatformNotification("1", "azerothcore/Keira3", "Search the fields",
                                                                   "Issue", "mention", null,
                                                                   DateTimeOffset.Now.AddHours(-3))),
            new NotificationEntry(client, new PlatformNotification("2", "azerothcore/azerothcore-wotlk",
                                                                   "fix(DB): Arathi Basin flag", "PullRequest",
                                                                   "review_requested", null, DateTimeOffset.Now))
        };
        List<string> marked = new List<string>();
        NotificationsWindow window = new NotificationsWindow(
            () => Task.FromResult<IReadOnlyList<NotificationEntry>>(entries.ToList()),
            entry =>
            {
                marked.Add(entry.Notification.Id);
                return Task.FromResult(true);
            }, _ => { });
        Task task = window.ShowDialog(owner);
        Ui.Pump(() => Shows(window, "2 unread"));
        Assert.NotNull(Ui.Find<TextBlock>(window, text => text.Text?.Contains("Review requested") == true));

        // The newest is first and picked; marking it read leaves the other
        Ui.Find<Button>(window, button => button.Content as string == "Mark as read")
          .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Ui.Pump(() => marked.Count == 1);
        Assert.Equal("2", marked[0]);
        Ui.Pump(() => Shows(window, "1 unread"));
        Assert.True(Shows(window, "1 unread"), "one is left");
        Assert.False(task.IsCompleted, "the window stays open");
        window.Close();
        Ui.Pump(() => task.IsCompleted);
        owner.Close();
    }

    // Found repositories come with the first match picked; the rest can be removed or re-created
    [AvaloniaFact]
    public void MissingScanAppliesTheChoices()
    {
        Window owner = Owner();
        List<string> missing = new List<string> { "/old/Z_Urras", "/old/Gone", "/old/Lost" };
        List<Urras.Core.Git.MissingMatch> found = new List<Urras.Core.Git.MissingMatch>
        {
            new Urras.Core.Git.MissingMatch("/old/Z_Urras", new List<Urras.Core.Git.FoundRepository>
            {
                new Urras.Core.Git.FoundRepository("/new/Z_Urras", null)
            }),
            new Urras.Core.Git.MissingMatch("/old/Gone", new List<Urras.Core.Git.FoundRepository>()),
            new Urras.Core.Git.MissingMatch("/old/Lost", new List<Urras.Core.Git.FoundRepository>())
        };
        MissingScanWindow window = new MissingScanWindow(new AppSettings(), missing,
                                                         new Dictionary<string, string>(), found);
        Task<MissingScanResult?> task = window.ShowDialog<MissingScanResult?>(owner);
        Ui.Pump(() => window.IsVisible);
        Assert.NotNull(Ui.Find<TextBlock>(window, text => text.Text == "No repositories were found for:"));
        List<ComboBox> actions = window.GetVisualDescendants().OfType<ComboBox>().ToList();
        Assert.Equal(2, actions.Count);
        actions[0].SelectedIndex = 1;
        actions[1].SelectedIndex = 2;
        Ui.Find<Button>(window, button => button.Content as string == "Apply")
          .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Ui.Pump(() => task.IsCompleted);
        Assert.Equal("/new/Z_Urras", task.Result?.Moves["/old/Z_Urras"]);
        Assert.Equal("/old/Gone", Assert.Single(task.Result!.Removes));
        Assert.Equal("/old/Lost", Assert.Single(task.Result!.Recreates));
        owner.Close();
    }

    [AvaloniaFact]
    public void ThemeEditorAndUnsavedChangesOpenAndClose()
    {
        Window owner = Owner();
        string folder = Path.Combine(TestApp.SettingsFolder, "themes-test");
        Urras.Core.Settings.Theme theme = Urras.Core.Settings.Theme.BuiltIn(ThemeBase.Dark).Copy("Test");
        Ui.OpenAndClose(owner, () => new ThemeEditorWindow(theme, new ThemeStore(folder)).ShowDialog<bool>(owner));
        Dialogs.UnsavedChoice choice = Ui.OpenAndClose(owner, () => Dialogs.UnsavedChangesAsync(
            owner, new[] { "Changed Theme from Dark to Light (Appearance)" }));
        Assert.Equal(Dialogs.UnsavedChoice.KeepEditing, choice);
        owner.Close();
    }

    // A ready-made theme is edited in place: Restore defaults brings back its colours, and saving them drops the file
    [AvaloniaFact]
    public void ThemeEditorRestoresDefaults()
    {
        string folder = Path.Combine(TestApp.SettingsFolder, "themes-restore");
        ThemeStore store = new ThemeStore(folder);
        Urras.Core.Settings.Theme preset = ThemePresets.Find(ThemePresets.FEL)!;
        ThemeEditorWindow editor = new ThemeEditorWindow(preset.Copy(preset.Name), store);
        editor.Show();
        Ui.Pump();
        List<TextBox> values = editor.GetVisualDescendants().OfType<TextBox>().ToList();
        values[0].Text = "#123456";
        Click(editor, "Save");
        Assert.Equal("#123456", store.Find(preset.Name)!.Colour(ThemeColours.All[0].Key));

        editor = new ThemeEditorWindow(store.Find(preset.Name)!, store);
        editor.Show();
        Ui.Pump();
        values = editor.GetVisualDescendants().OfType<TextBox>().ToList();
        Click(editor, "Restore defaults");
        Assert.Equal(preset.Colour(ThemeColours.All[0].Key), values[0].Text);
        Click(editor, "Save");
        Assert.Null(store.Find(preset.Name));
    }

    private static void Click(Window window, string text)
    {
        window.GetVisualDescendants().OfType<Button>().First(button => Equals(button.Content, text))
              .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Ui.Pump();
    }

    // Typing replaces the list's rows, which once crashed Urras when a recycled row had no item
    [AvaloniaFact]
    public void QuickLaunchFiltersAsYouType()
    {
        List<QuickItem> items = Enumerable.Range(0, 40)
                                          .Select(number => new QuickItem("Repository " + number, "Repository",
                                                                          () => Task.CompletedTask))
                                          .ToList();
        QuickLaunchWindow window = new QuickLaunchWindow(items);
        window.Show();
        Ui.Pump();
        TextBox search = window.GetVisualDescendants().OfType<TextBox>().First();
        foreach (string text in new[] { "r", "re", "repository 1", "", "zz", "3" })
        {
            search.Text = text;
            Ui.Pump();
        }

        ListBox list = window.GetVisualDescendants().OfType<ListBox>().First();
        Assert.True(list.ItemCount > 0);
        window.Close();
    }

    // With one taskbar entry chosen, the main window keeps it and the other windows stay out of the taskbar
    [AvaloniaFact]
    public void MainWindowStaysInTheTaskbar()
    {
        AppSettings settings = new AppSettings { ShowWindowsInTaskbar = false };
        settings.Save();
        MainWindow window = new MainWindow();
        window.Show();
        Ui.Pump();
        Window dialog = new Window();
        dialog.Show(window);
        Ui.Pump();
        Assert.True(window.ShowInTaskbar);
        Assert.False(dialog.ShowInTaskbar);
        dialog.Close();
        window.Close();
    }

    // Closing Options after changing something asks first; Discard closes it without saving
    [AvaloniaFact]
    public void OptionsAsksBeforeLosingChanges()
    {
        AppSettings settings = new AppSettings();
        settings.Save();
        MainWindow window = new MainWindow();
        window.Show();
        Ui.Pump();
        window.FindControl<MenuItem>("SettingsButton")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Ui.Pump(() => window.OwnedWindows.Count > 0);
        OptionsWindow options = Assert.IsType<OptionsWindow>(window.OwnedWindows[^1]);
        Ui.VisitEveryPage(options);
        Ui.Find<ListBox>(options, list => list.ItemsSource is string[]).SelectedItem = OptionsWindow.AppearanceSection;
        Ui.Pump();

        CheckBox taskbar = Ui.Find<CheckBox>(options, box => (box.Content as string)?.Contains("taskbar") == true);
        taskbar.IsChecked = !taskbar.IsChecked;
        options.Close(false);
        Ui.Pump(() => options.OwnedWindows.Count > 0);
        Window question = options.OwnedWindows[^1];
        Assert.Equal("Unsaved changes", question.Title);

        Ui.Find<Button>(question, button => button.Content as string == "Discard")
          .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Ui.Pump(() => !options.IsVisible);
        Assert.False(options.IsVisible);
        Assert.False(AppSettings.Load().ShowWindowsInTaskbar);
        window.Close();
    }
}
