using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Urras.Core.Accounts;
using Urras.Core.Assistant;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;
using Urras.Core.Syntax;

namespace Urras.App;

// Accounts change straight away; everything else is applied by Save, which closes with true
public sealed class OptionsWindow : Window
{
    public static readonly string AccountsSection = Tr.T("OPTIONS.SECTION_ACCOUNTS");
    public static readonly string IntegrationsSection = Tr.T("OPTIONS.SECTION_INTEGRATIONS");
    public static readonly string GitSection = Tr.T("OPTIONS.SECTION_GIT");
    public static readonly string AppearanceSection = Tr.T("OPTIONS.SECTION_APPEARANCE");
    public static readonly string PromptsSection = Tr.T("OPTIONS.SECTION_PROMPTS");
    public static readonly string AssistantSection = Tr.T("OPTIONS.SECTION_ASSISTANT");
    public static readonly string AdvancedSection = Tr.T("OPTIONS.SECTION_ADVANCED");
    public static readonly string LanguageSection = Tr.T("OPTIONS.SECTION_LANGUAGE");

    private const double WINDOW_WIDTH = 820;
    private const double WINDOW_HEIGHT = 620;
    private const double SIDEBAR_WIDTH = 170;

    private static readonly string[] Sections =
    {
        AccountsSection, IntegrationsSection, GitSection, AppearanceSection, LanguageSection, PromptsSection,
        AssistantSection, AdvancedSection
    };
    private static readonly int[] TabSizes = { 1, 2, 3, 4, 5, 6, 8, 10, 12 };
    private static readonly int[] FetchIntervals = { 0, 5, 10, 15, 30, 60 };
    private static IBrush MutedBrush => ThemeBrushes.MutedText;

    private readonly AppSettings _settings;
    private readonly AccountManager _accounts;
    private readonly Func<Window, AccountKind, Task> _addAccount;
    private readonly ContentControl _page = new ContentControl();
    private const double BADGE_RADIUS = 4;
    private const double BADGE_PADDING_X = 6;
    private const double BADGE_PADDING_Y = 1;
    private const double BADGE_FONT_SIZE = 11;
    // A site's own icon beside the account's name
    private const double SITE_ICON_SIZE = 18;
    private const double BUTTON_ICON_SIZE = 16;
    private const double PROGRAM_ICON_SIZE = 16;
    private const double NOT_INSTALLED_OPACITY = 0.55;
    private static readonly string FollowThemeLabel = Tr.T("OPTIONS.FOLLOW_THEME");
    // An account's picture, and the ring around it
    private const double ACCOUNT_PICTURE = 36;
    private const double RING_WIDTH = 2;
    private const double RING_GAP = 2;

    // Space around each page, inside its scroll area (the scroll area's own padding cut off the end of long lines)
    private static readonly Thickness PagePadding = new Thickness(16, 0, 8, 0);

    private readonly Dictionary<string, Control> _pages = new Dictionary<string, Control>();
    private readonly SettingTracker _tracker = new SettingTracker();

    // Set once the window may close without asking about unsaved changes
    private bool _closeAllowed;
    private readonly StackPanel _accountList = new StackPanel { Spacing = 10 };
    private readonly TextBox _githubAppId = new TextBox { Watermark = Tr.T("OPTIONS.GITHUB_OAUTH_APP_CLIENT") };
    private readonly TextBox _gitlabAppId = new TextBox { Watermark = Tr.T("OPTIONS.GITLAB_APPLICATION_ID") };

    // Integrations
    private readonly ComboBox _editor;
    private readonly TextBox _editorPath = new TextBox { Watermark = Tr.T("OPTIONS.PATH_PROGRAM") };
    private readonly TextBox _editorArguments = new TextBox();
    private readonly ComboBox _shell;
    private readonly TextBox _shellPath = new TextBox { Watermark = Tr.T("OPTIONS.PATH_PROGRAM") };
    private readonly TextBox _shellArguments = new TextBox();

    // Git
    private readonly TextBox _userName = new TextBox();
    private readonly TextBox _userEmail = new TextBox();
    private readonly TextBox _defaultBranch = new TextBox { Watermark = "main" };
    // Commit signing: off, with an SSH key, or with a GPG key
    private static readonly string[] SigningChoices = { Tr.T("OPTIONS.OFF"), Tr.T("OPTIONS.SSH_KEY"),
                                                       Tr.T("OPTIONS.GPG_KEY") };
    private readonly ComboBox _signing = new ComboBox
    {
        ItemsSource = SigningChoices,
        SelectedIndex = 0,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly TextBox _signingKey = new TextBox { Watermark = Tr.T("OPTIONS.SSH_ID_ED25519_PUB") };
    private string? _loadedSigning;
    private string? _loadedFormat;
    private string? _loadedKey;
    private readonly CheckBox _checkUpdates;
    private readonly ComboBox _closeButton;
    private readonly CheckBox _confirmExit;
    private string? _loadedName;
    private string? _loadedEmail;
    private string? _loadedBranch;

    // Appearance
    private readonly RadioButton[] _themes;
    private readonly ComboBox _dateFormat;
    private readonly ComboBox _timeFormat;
    private readonly ComboBox _tabSize;
    private readonly ComboBox _language = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _translatedBy = new TextBlock { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _inlineHighlight;
    private readonly CheckBox _jumpToChange;
    private readonly CheckBox _fileGap;
    private readonly CheckBox _relativeDates;
    private readonly ComboBox _codeColours;
    private readonly ComboBox _previewImages;
    private readonly ComboBox _font;
    private readonly ComboBox _fontSize;
    private readonly ComboBox _themeFont;
    private readonly ComboBox _themeSize;
    private readonly TextBlock _themeTextTitle = new TextBlock { FontWeight = FontWeight.SemiBold,
                                                                 Margin = new Thickness(0, 8, 0, 0) };
    private readonly List<string> _fonts = TextLook.SystemFonts();
    private Dictionary<string, ThemeText> _themeText;
    private string? _textTheme;
    private readonly ComboBox _colours = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ThemeStore _themeStore = ThemeStore.Default;
    private const string BUILT_IN_COLOURS = AppSettings.BUILT_IN_COLOURS;
    private static readonly string SystemFont = Tr.T("OPTIONS.SYSTEM_FONT");
    private static readonly string SameForAll = Tr.T("OPTIONS.SAME_FOR_ALL");
    private readonly ThemePreview _preview = new ThemePreview { Margin = new Thickness(0, 8, 0, 0) };
    // The listed themes by name, read once per listing rather than once per row drawn
    private Dictionary<string, Urras.Core.Settings.Theme> _listedThemes =
        new Dictionary<string, Urras.Core.Settings.Theme>(StringComparer.OrdinalIgnoreCase);

    // Prompts
    private readonly CheckBox _confirmRemoveRepository;
    private readonly CheckBox _confirmDiscard;
    private readonly CheckBox _confirmDropStash;
    private readonly CheckBox _confirmCheckout;
    private readonly CheckBox _confirmRemoveWorktree;
    private readonly CheckBox _lengthWarning;
    private readonly CheckBox _gitErrors;
    private readonly RadioButton[] _switching;

    // AI assistant
    private static readonly string[] AssistantKinds =
    {
        Tr.T("OPTIONS.OFF"), Tr.T("OPTIONS.OPENAI_COMPATIBLE_OPENAI_OPENROUTER"), Tr.T("OPTIONS.ANTHROPIC"),
        Tr.T("OPTIONS.COMMAND_LINE_AGENT")
    };
    private readonly ComboBox _assistantKind;
    private readonly TextBox _assistantEndpoint = new TextBox();
    private readonly TextBox _assistantModel = new TextBox { Watermark = Tr.T("OPTIONS.MODEL_NAME_SERVICE_LISTS") };
    private readonly TextBox _assistantKey = new TextBox { PasswordChar = '•' };
    private readonly TextBox _assistantCommand = new TextBox { Watermark = Tr.T("OPTIONS.SUCH_CLAUDE_P") };
    private bool _forgetKey;

    // Advanced
    private readonly ComboBox _autoFetch;
    private readonly CheckBox _checkWhitespace;
    private readonly CheckBox _hideUntracked;
    private readonly CheckBox _fullScrollBars;
    private readonly CheckBox _windowsInTaskbar;
    private readonly ComboBox _forkDefault;

    public OptionsWindow(AppSettings settings, AccountManager accounts, Func<Window, AccountKind, Task> addAccount,
                         string? section = null)
    {
        _settings = settings;
        _accounts = accounts;
        _addAccount = addAccount;
        Title = Tr.T("OPTIONS.OPTIONS");
        Width = WINDOW_WIDTH;
        Height = WINDOW_HEIGHT;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _editor = Combo(SystemShell.EditorNames, settings.Editor.Name);
        _shell = Combo(SystemShell.ShellNames, settings.Shell.Name);
        _editor.ItemTemplate = ProgramTemplate;
        _shell.ItemTemplate = ProgramTemplate;
        _editorPath.Text = settings.Editor.Path;
        _editorArguments.Text = settings.Editor.Arguments;
        _shellPath.Text = settings.Shell.Path;
        _shellArguments.Text = settings.Shell.Arguments;

        _themes = new[] { Radio(Tr.T("OPTIONS.SYSTEM"), "theme"), Radio(Tr.T("OPTIONS.DARK"), "theme"),
                         Radio(Tr.T("OPTIONS.LIGHT"), "theme") };
        _themes[(int)settings.Theme].IsChecked = true;
        _dateFormat = Combo(DisplayFormats.Dates.Select(DisplayFormats.Example).ToList(),
                            DisplayFormats.Example(settings.DateFormat));
        _timeFormat = Combo(DisplayFormats.Times.Select(DisplayFormats.Example).ToList(),
                            DisplayFormats.Example(settings.TimeFormat));
        _relativeDates = Check(Tr.T("OPTIONS.SHOW_HOW_LONG_AGO"),
                               settings.RelativeDates);
        _tabSize = Combo(TabSizes.Select(size => size == AppSettings.DEFAULT_TAB_SIZE ? Tr.T("OPTIONS.DEFAULT_SIZE",
                                                                                             ("size", size))
                                                                                        : size.ToString()).ToList(),
                         null);
        _tabSize.SelectedIndex = Math.Max(0, Array.IndexOf(TabSizes, settings.TabSize));
        _inlineHighlight = Combo(new List<string> { Tr.T("OPTIONS.ONLY_CHARACTERS_CHANGED"),
                                                   Tr.T("OPTIONS.WHOLE_WORDS") }, null);
        _inlineHighlight.SelectedIndex = settings.InlineHighlight == InlineHighlight.Words ? 1 : 0;
        _jumpToChange = Check(Tr.T("OPTIONS.SCROLL_FIRST_CHANGE_WHEN"), settings.JumpToFirstChange);
        _fileGap = Check(Tr.T("OPTIONS.LEAVE_GAP_BEFORE_EACH"), settings.CombinedFileGap);
        _codeColours = Combo(CodeColourer.Schemes.Select(CodeColourer.Describe).Prepend(FollowThemeLabel).ToList(),
                             settings.CodeColours.Length == 0 ? FollowThemeLabel
                                                              : CodeColourer.Describe(settings.CodeColours));
        _previewImages = Combo(new List<string>
        {
            Tr.T("OPTIONS.DON_SHOW_PICTURES"), Tr.T("OPTIONS.PICTURES_REPOSITORY"),
            Tr.T("OPTIONS.PICTURES_REPOSITORY_INTERNET")
        }, null);
        _previewImages.SelectedIndex = (int)settings.PreviewImages;
        _font = TextLook.FontPicker(SystemFont, _fonts);
        TextLook.ChooseFont(_font, _fonts, settings.FontFamily);
        _fontSize = TextLook.SizePicker(null);
        TextLook.ChooseSize(_fontSize, false, settings.FontSize);
        _themeFont = TextLook.FontPicker(SameForAll, _fonts);
        _themeSize = TextLook.SizePicker(SameForAll);
        _themeText = settings.ThemeText.ToDictionary(entry => entry.Key, entry => new ThemeText
        {
            FontSize = entry.Value.FontSize,
            FontFamily = entry.Value.FontFamily
        }, StringComparer.OrdinalIgnoreCase);

        PromptSettings prompts = settings.Prompts;
        _confirmRemoveRepository = Check(Tr.T("OPTIONS.REMOVING_REPOSITORIES_LIST"), prompts.RemovingRepositories);
        _confirmDiscard = Check(Tr.T("OPTIONS.DISCARDING_CHANGES"), prompts.DiscardingChanges);
        _confirmDropStash = Check(Tr.T("OPTIONS.DROPPING_STASH"), prompts.DroppingStashes);
        _confirmCheckout = Check(Tr.T("OPTIONS.CHECKING_OUT_COMMIT"), prompts.CheckingOutCommits);
        _confirmRemoveWorktree = Check(Tr.T("OPTIONS.REMOVING_WORKTREES"), prompts.RemovingWorktrees);
        _lengthWarning = Check(Tr.T("OPTIONS.SHOW_SUMMARY_LENGTH_COUNTER"), prompts.ShowCommitLengthWarning);
        _gitErrors = Check(Tr.T("OPTIONS.SHOW_GIT_ERRORS_WINDOW"), prompts.ShowingGitErrors);
        _switching = new[]
        {
            Radio(Tr.T("OPTIONS.ASK_ME_WHERE_CHANGES"), "switch"),
            Radio(Tr.T("OPTIONS.ALWAYS_BRING_MY_CHANGES"), "switch"),
            Radio(Tr.T("OPTIONS.ALWAYS_STASH_THEM_LEAVE"), "switch"),
            Radio(Tr.T("OPTIONS.KEEP_THEM_EACH_BRANCH"), "switch")
        };
        _switching[(int)prompts.SwitchingWithChanges].IsChecked = true;

        _autoFetch = Combo(FetchIntervals.Select(minutes => minutes == 0 ? Tr.T("OPTIONS.OFF")
                                                                         : Tr.Count("OPTIONS.EVERY_MINUTES", minutes))
                                         .ToList(), null);
        _autoFetch.SelectedIndex = Math.Max(0, Array.IndexOf(FetchIntervals, settings.AutoFetchMinutes));
        _checkWhitespace = Check(Tr.T("OPTIONS.ASK_BEFORE_COMMITTING_WHITESPACE"),
                                 settings.CheckWhitespaceBeforeCommit);
        _hideUntracked = Check(Tr.T("OPTIONS.HIDE_UNTRACKED_FILES_CHANGES"), settings.HideUntracked);
        _checkUpdates = Check(Tr.T("OPTIONS.CHECK_GITHUB_NEW_VERSION"), settings.CheckForUpdates);
        _closeButton = Combo(new List<string> { Tr.T("OPTIONS.EXIT_URRAS_COMPLETELY"),
                                               Tr.T("OPTIONS.MINIMISE_URRAS_SYSTEM_TRAY") }, null);
        _closeButton.SelectedIndex = (int)settings.CloseButton;
        // Only where there's always a notification area to come back from
        _closeButton.IsEnabled = MainWindow.TrayWorks;
        _confirmExit = Check(Tr.T("OPTIONS.ASK_BEFORE_EXITING_URRAS"), settings.ConfirmBeforeExit);
        _forkDefault = Combo(new List<string>
        {
            Tr.T("OPTIONS.ASK_EACH_FORK"), Tr.T("OPTIONS.CONTRIBUTE_PARENT_PROJECT"), Tr.T("OPTIONS.USE_FORKS_MY_OWN")
        }, null);
        _forkDefault.SelectedIndex = (int)settings.DefaultForkTarget;
        _fullScrollBars = Check(Tr.T("OPTIONS.ALWAYS_SHOW_FULL_SCROLL"),
                                settings.AlwaysShowScrollBars);
        _windowsInTaskbar = Check(Tr.T("OPTIONS.SHOW_EACH_URRAS_WINDOW"),
                                  settings.ShowWindowsInTaskbar);

        _pages[AccountsSection] = AccountsPage();
        _pages[IntegrationsSection] = IntegrationsPage();
        _pages[GitSection] = GitPage();
        _pages[AppearanceSection] = AppearancePage();
        _pages[LanguageSection] = LanguagePage();
        _pages[PromptsSection] = PromptsPage();
        _assistantKind = Combo(AssistantKinds, null);
        _assistantKind.SelectedIndex = (int)settings.Assistant.Kind;
        _assistantEndpoint.Text = settings.Assistant.Endpoint;
        _assistantModel.Text = settings.Assistant.Model;
        _assistantCommand.Text = settings.Assistant.Command;
        _pages[AssistantSection] = AssistantPage();
        _pages[AdvancedSection] = AdvancedPage();
        foreach (string page in _pages.Keys.ToList())
            _pages[page] = new ScrollViewer { Content = new Border { Padding = PagePadding, Child = _pages[page] } };

        ListBox sidebar = new ListBox { ItemsSource = Sections, Width = SIDEBAR_WIDTH };
        sidebar.SelectionChanged += (_, _) =>
        {
            // Each page keeps its own scroll area: a page can only sit in one, so visiting it again reuses it
            if (sidebar.SelectedItem is string name)
                _page.Content = _pages[name];
        };

        Button save = new Button { Content = Tr.T("COMMON.SAVE"), IsDefault = true, Classes = { "accent" } };
        Button cancel = new Button { Content = Tr.T("COMMON.CANCEL"), IsCancel = true };
        save.Click += async (_, _) => await SaveAsync();
        cancel.Click += (_, _) => Close(false);
        StackPanel buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);

        DockPanel root = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        DockPanel.SetDock(sidebar, Dock.Left);
        root.Children.Add(buttons);
        root.Children.Add(sidebar);
        root.Children.Add(_page);
        Content = root;

        sidebar.SelectedItem = section != null && Sections.Contains(section) ? section : AccountsSection;
        TrackSettings();
        Opened += async (_, _) => await LoadGitSettingsAsync();
    }

    // Leaving with unsaved changes asks first, listing each one
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeAllowed || e.Cancel)
            return;

        List<SettingChange> changes = _tracker.Changes();
        if (changes.Count == 0)
            return;

        e.Cancel = true;
        _ = AskAboutChangesAsync(changes);
    }

    private async Task AskAboutChangesAsync(List<SettingChange> changes)
    {
        switch (await Dialogs.UnsavedChangesAsync(this, changes.Select(change => change.ToString()).ToList()))
        {
            case Dialogs.UnsavedChoice.Save:
            {
                await SaveAsync();
                break;
            }
            case Dialogs.UnsavedChoice.Discard:
            {
                _closeAllowed = true;
                Close(false);
                break;
            }
            default:
            {
                break;
            }
        }
    }

    // What each setting showed when the window opened, to compare with when it closes
    private void TrackSettings()
    {
        _tracker.Track(AccountsSection, Tr.T("OPTIONS.GITHUB_CLIENT_ID"), () => Text(_githubAppId));
        _tracker.Track(AccountsSection, Tr.T("OPTIONS.GITLAB_APPLICATION_ID"), () => Text(_gitlabAppId));
        _tracker.Track(AccountsSection, Tr.T("OPTIONS.FORKS"), () => Selected(_forkDefault));
        _tracker.Track(IntegrationsSection, Tr.T("OPTIONS.EXTERNAL_EDITOR"), () => Selected(_editor));
        _tracker.Track(IntegrationsSection, Tr.T("OPTIONS.EDITOR_PATH"), () => Text(_editorPath));
        _tracker.Track(IntegrationsSection, Tr.T("OPTIONS.EDITOR_ARGUMENTS"), () => Text(_editorArguments));
        _tracker.Track(IntegrationsSection, Tr.T("OPTIONS.SHELL"), () => Selected(_shell));
        _tracker.Track(IntegrationsSection, Tr.T("OPTIONS.SHELL_PATH"), () => Text(_shellPath));
        _tracker.Track(IntegrationsSection, Tr.T("OPTIONS.SHELL_ARGUMENTS"), () => Text(_shellArguments));
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.THEME"), () => Chosen(_themes));
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.COLOURS"), () => Selected(_colours));
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.DATE_FORMAT"), () => Selected(_dateFormat));
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.TIME_FORMAT"), () => Selected(_timeFormat));
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.HOW_LONG_AGO"), () => OnOff(_relativeDates));
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.TAB_SIZE"), () => Selected(_tabSize));
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.MARKED_CHANGED_LINES"), () => Selected(_inlineHighlight));
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.SCROLL_FIRST_CHANGE"), () => OnOff(_jumpToChange));
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.GAP_BEFORE_EACH_FILE"), () => OnOff(_fileGap));
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.CODE_COLOURS"),
                       () => _codeColours.SelectedItem as string ?? string.Empty);
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.PICTURES_PREVIEWS"), () => Selected(_previewImages));
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.FONT"), () => Selected(_font));
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.TEXT_SIZE"), () => Selected(_fontSize));
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.TEXT_PER_THEME"), ThemeTextSummary);
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.FULL_SCROLL_BARS"), () => OnOff(_fullScrollBars));
        _tracker.Track(AppearanceSection, Tr.T("OPTIONS.EVERY_WINDOW_TASKBAR"), () => OnOff(_windowsInTaskbar));
        foreach (CheckBox box in new[]
                 {
                     _confirmRemoveRepository, _confirmDiscard, _confirmDropStash, _confirmCheckout,
                     _confirmRemoveWorktree, _lengthWarning, _gitErrors
                 })
            _tracker.Track(PromptsSection, box.Content as string ?? Tr.T("OPTIONS.PROMPT"), () => OnOff(box));
        _tracker.Track(PromptsSection, Tr.T("OPTIONS.SWITCHING_BRANCHES_CHANGES"), () => Chosen(_switching));
        _tracker.Track(AssistantSection, Tr.T("OPTIONS.AI_ASSISTANT"), () => Selected(_assistantKind));
        _tracker.Track(AssistantSection, Tr.T("OPTIONS.ADDRESS"), () => Text(_assistantEndpoint));
        _tracker.Track(AssistantSection, Tr.T("OPTIONS.MODEL"), () => Text(_assistantModel));
        _tracker.Track(AssistantSection, Tr.T("OPTIONS.COMMAND"), () => Text(_assistantCommand));
        // The key itself is never shown, only that it will change
        _tracker.Track(AssistantSection, Tr.T("OPTIONS.KEY"), () => _forgetKey ? "none" :
                                               string.IsNullOrWhiteSpace(_assistantKey.Text) ? Tr.T("OPTIONS.SAVED_KEY")
                                                                                             : Tr.T("OPTIONS.NEW_KEY"));
        _tracker.Track(AdvancedSection, Tr.T("OPTIONS.BACKGROUND_FETCH"), () => Selected(_autoFetch));
        _tracker.Track(AdvancedSection, Tr.T("OPTIONS.WHITESPACE_CHECK"), () => OnOff(_checkWhitespace));
        _tracker.Track(AdvancedSection, Tr.T("OPTIONS.UPDATE_CHECK"), () => OnOff(_checkUpdates));
        _tracker.Track(AdvancedSection, Tr.T("OPTIONS.CLOSE_BUTTON"), () => Selected(_closeButton));
        _tracker.Track(AdvancedSection, Tr.T("OPTIONS.ASK_BEFORE_EXITING"), () => OnOff(_confirmExit));
        _tracker.Track(AdvancedSection, Tr.T("OPTIONS.HIDE_UNTRACKED_FILES"), () => OnOff(_hideUntracked));
    }

    private static string Text(TextBox box)
    {
        return box.Text?.Trim() ?? string.Empty;
    }

    private static string Selected(ComboBox box)
    {
        return box.SelectedItem?.ToString() ?? string.Empty;
    }

    private static string OnOff(CheckBox box)
    {
        return box.IsChecked == true ? "on" : "off";
    }

    private static string Chosen(RadioButton[] group)
    {
        return group.FirstOrDefault(radio => radio.IsChecked == true)?.Content as string ?? string.Empty;
    }

    // Pages

    private Control AccountsPage()
    {
        ShowAccounts();
        WrapPanel signIn = new WrapPanel();
        foreach (AccountKind kind in Enum.GetValues<AccountKind>())
        {
            Image icon = new Image
            {
                Width = BUTTON_ICON_SIZE,
                Height = BUTTON_ICON_SIZE,
                VerticalAlignment = VerticalAlignment.Center,
                IsVisible = false
            };
            StackPanel content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(icon);
            content.Children.Add(new TextBlock { Text = Tr.T("OPTIONS.SIGN", ("kind", Account.PlatformName(kind))),
                                                 VerticalAlignment = VerticalAlignment.Center });
            Button button = new Button { Content = content, Margin = new Thickness(0, 0, 8, 8) };
            _ = ShowSiteIconAsync(KnownHost(kind), icon, null);
            button.Click += async (_, _) => await AddAccountAsync(kind);
            signIn.Children.Add(button);
        }

        _githubAppId.Text = _settings.GitHubClientId;
        _gitlabAppId.Text = _settings.GitLabClientId;
        return Page(Heading(Tr.T("OPTIONS.ACCOUNTS")), _accountList, signIn,
                    Note(Tr.T("OPTIONS.ACCOUNTS_LET_YOU_ADD")),
                    Heading(Tr.T("OPTIONS.SIGNING_THROUGH_BROWSER")),
                    Note(Tr.T("OPTIONS.GITHUB_GITLAB_COM_SIGN")),
                    Links.ToPage(Tr.T("OPTIONS.HOW_REGISTER_URRAS_DOCS"), Links.Document("docs/oauth.md")),
                    Label(Tr.T("OPTIONS.GITHUB_CLIENT_ID")), _githubAppId, Label(Tr.T("OPTIONS.GITLAB_APPLICATION_ID")),
                    _gitlabAppId,
                    Heading(Tr.T("OPTIONS.FORKS")), _forkDefault,
                    Note(Tr.T("OPTIONS.WHERE_PULL_REQUESTS_VIEW")));
    }

    // The site's own icon, or a badge with the platform's name in the theme's colours until or unless it loads
    private static Control PlatformBadge(Account account)
    {
        AccountKind kind = account.Kind;
        // Codeberg runs Forgejo, a kind of Gitea, but is better known by its own name
        string name = kind == AccountKind.Gitea && account.WebHost == "codeberg.org" ? "Codeberg"
                                                                                      : Account.PlatformName(kind);
        Border badge = new Border
        {
            Background = ThemeBrushes.Get(ThemeColours.BADGE),
            CornerRadius = new CornerRadius(BADGE_RADIUS),
            Padding = new Thickness(BADGE_PADDING_X, BADGE_PADDING_Y),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = name, FontSize = BADGE_FONT_SIZE, FontWeight = FontWeight.SemiBold }
        };
        Image icon = new Image
        {
            Width = SITE_ICON_SIZE,
            Height = SITE_ICON_SIZE,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false
        };
        Panel mark = new Panel { VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(mark, name + " (" + account.WebHost + ")");
        mark.Children.Add(badge);
        mark.Children.Add(icon);
        _ = ShowSiteIconAsync(account.WebHost, icon, badge);
        return mark;
    }

    // The site's icon in place of, or beside, its name when it loads; the name stays when it doesn't
    private static async Task ShowSiteIconAsync(string host, Image icon, Control? badge)
    {
        if (await SiteIcons.GetAsync(host) is not { } picture)
            return;
        icon.Source = picture;
        icon.IsVisible = true;
        if (badge != null)
            badge.IsVisible = false;
    }

    // Where a platform's icon comes from; a self-hosted kind borrows its public site's
    private static string KnownHost(AccountKind kind)
    {
        return kind switch
        {
            AccountKind.GitHub or AccountKind.GitHubEnterprise => "github.com",
            AccountKind.GitLab => "gitlab.com",
            AccountKind.Gitea => "gitea.com",
            _ => "bitbucket.org"
        };
    }

    private void ShowAccounts()
    {
        _accountList.Children.Clear();
        if (_accounts.Accounts.Count == 0)
            _accountList.Children.Add(Note(Tr.T("OPTIONS.NOT_SIGNED")));

        foreach (Account account in _accounts.Accounts.ToList())
        {
            Button signOut = new Button { Content = Tr.T("OPTIONS.SIGN_OUT"),
                                         VerticalAlignment = VerticalAlignment.Center };
            signOut.Click += async (_, _) =>
            {
                await _accounts.RemoveAsync(account);
                ShowAccounts();
            };

            StackPanel names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            StackPanel title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            title.Children.Add(PlatformBadge(account));
            title.Children.Add(new TextBlock
            {
                Text = account.Name ?? account.Username,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            names.Children.Add(title);
            names.Children.Add(new TextBlock { Text = "@" + account.Username + "  ·  " + account.WebHost,
                                               Foreground = MutedBrush });
            DockPanel row = new DockPanel();
            // A ring with a small gap, so a dark or busy picture still stands out from the page
            Border avatar = new Border
            {
                CornerRadius = new CornerRadius(ACCOUNT_PICTURE / 2 + RING_GAP + RING_WIDTH),
                BorderThickness = new Thickness(RING_WIDTH),
                BorderBrush = ThemeBrushes.Get(ThemeColours.MUTED_TEXT),
                Padding = new Thickness(RING_GAP),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new AvatarView
                {
                    Url = account.AvatarUrl,
                    PersonName = account.Name ?? account.Username,
                    Width = ACCOUNT_PICTURE,
                    Height = ACCOUNT_PICTURE
                }
            };
            DockPanel.SetDock(avatar, Dock.Left);
            DockPanel.SetDock(signOut, Dock.Right);
            row.Children.Add(avatar);
            row.Children.Add(signOut);
            row.Children.Add(names);
            OpensProfile(avatar, account);
            OpensProfile(names, account);
            row.ContextMenu = ProfileMenu(account);
            _accountList.Children.Add(row);
        }
    }

    // A click on the picture or names opens the account's page on its website
    private static void OpensProfile(Control control, Account account)
    {
        control.Cursor = new Cursor(StandardCursorType.Hand);
        // The gaps between the names count too
        if (control is Panel { Background: null } panel)
            panel.Background = Brushes.Transparent;
        ToolTip.SetTip(control, Tr.T("OPTIONS.OPEN", ("account", account.ProfileUrl)));
        control.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
                return;
            e.Handled = true;
            SystemShell.OpenUrl(account.ProfileUrl);
        };
    }

    // Right-click: open the profile, or copy the username
    private ContextMenu ProfileMenu(Account account)
    {
        MenuItem open = new MenuItem { Header = Tr.T("OPTIONS.OPEN_PROFILE") };
        open.Click += (_, _) => SystemShell.OpenUrl(account.ProfileUrl);
        MenuItem copy = new MenuItem { Header = Tr.T("OPTIONS.COPY_USERNAME") };
        copy.Click += async (_, _) =>
        {
            if (Clipboard != null)
                await Clipboard.SetTextAsync(account.Username);
        };
        return new ContextMenu { ItemsSource = new[] { open, copy } };
    }

    private async Task AddAccountAsync(AccountKind kind)
    {
        await _addAccount(this, kind);
        ShowAccounts();
    }

    private Control IntegrationsPage()
    {
        StackPanel editorCustom = CustomProgram(_editorPath, _editorArguments);
        StackPanel shellCustom = CustomProgram(_shellPath, _shellArguments);
        editorCustom.IsVisible = _settings.Editor.IsCustom;
        shellCustom.IsVisible = _settings.Shell.IsCustom;
        _editor.SelectionChanged += (_, _) => editorCustom.IsVisible = _editor.SelectedItem is ProgramChoice.CUSTOM;
        _shell.SelectionChanged += (_, _) => shellCustom.IsVisible = _shell.SelectedItem is ProgramChoice.CUSTOM;

        return Page(Heading(Tr.T("OPTIONS.EXTERNAL_EDITOR")), _editor, editorCustom, Heading(Tr.T("OPTIONS.SHELL")),
                    _shell, shellCustom,
                    Note(Tr.T("OPTIONS.EDITOR_NOTE", ("placeholder", ProgramChoice.TARGET))));
    }

    private StackPanel CustomProgram(TextBox path, TextBox arguments)
    {
        Button choose = new Button { Content = Tr.T("OPTIONS.CHOOSE") };
        choose.Click += async (_, _) =>
        {
            IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(
                new FilePickerOpenOptions { Title = Tr.T("OPTIONS.CHOOSE_PROGRAM"), AllowMultiple = false });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } chosen)
                path.Text = chosen;
        };

        DockPanel pathRow = new DockPanel();
        DockPanel.SetDock(choose, Dock.Right);
        choose.Margin = new Thickness(6, 0, 0, 0);
        pathRow.Children.Add(choose);
        pathRow.Children.Add(path);

        StackPanel panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(Label(Tr.T("OPTIONS.PATH")));
        panel.Children.Add(pathRow);
        panel.Children.Add(Label(Tr.T("OPTIONS.ARGUMENTS")));
        panel.Children.Add(arguments);
        return panel;
    }

    private Control GitPage()
    {
        Button useNoreply = new Button { Content = Tr.T("OPTIONS.USE_MY_GITHUB_PRIVATE"), IsVisible = false };
        Account? github = _accounts.Accounts.FirstOrDefault(account => account.Kind == AccountKind.GitHub);
        if (github != null)
        {
            string noreply = github.Id + "+" + github.Username + "@users.noreply.github.com";
            useNoreply.IsVisible = true;
            ToolTip.SetTip(useNoreply, noreply);
            useNoreply.Click += (_, _) => _userEmail.Text = noreply;
        }

        return Page(Heading(Tr.T("OPTIONS.AUTHOR")), Label(Tr.T("COMMON.NAME")), _userName,
                    Label(Tr.T("OPTIONS.EMAIL")), _userEmail, useNoreply,
                    Heading(Tr.T("OPTIONS.DEFAULT_BRANCH_NEW_REPOSITORIES")), _defaultBranch,
                    Heading(Tr.T("OPTIONS.SIGN_COMMITS")), _signing, Label(Tr.T("OPTIONS.KEY")), _signingKey,
                    Note(Tr.T("OPTIONS.SIGNED_COMMITS_SHOW_VERIFIED")),
                    Note(Tr.T("OPTIONS.THESE_GO_YOUR_GLOBAL")));
    }

    private Control AppearancePage()
    {
        StackPanel themes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        foreach (RadioButton theme in _themes)
            themes.Children.Add(theme);

        // Each theme in the list shows its colours, and the picture below shows the chosen one
        _colours.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((name, _) =>
        {
            StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            if (name != null)
            {
                row.Children.Add(ThemePreview.Swatches(ThemeNamed(name)));
                row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            }

            return row;
        });
        ListColours(_settings.CustomTheme);
        _colours.SelectionChanged += (_, _) =>
        {
            ShowPreview();
            ShowThemeText();
        };
        ShowThemeText();
        foreach (RadioButton look in _themes)
            look.IsCheckedChanged += (_, _) => ShowPreview();
        ShowPreview();
        Button create = new Button { Content = Tr.T("OPTIONS.NEW_THEME") };
        Button edit = new Button { Content = Tr.T("OPTIONS.EDIT") };
        Button folder = new Button { Content = Tr.T("OPTIONS.OPEN_THEMES_FOLDER") };
        create.Click += async (_, _) => await NewThemeAsync();
        edit.Click += async (_, _) => await EditThemeAsync();
        folder.Click += (_, _) =>
        {
            Directory.CreateDirectory(_themeStore.Folder);
            SystemShell.OpenFolder(_themeStore.Folder);
        };
        ToolTip.SetTip(edit, Tr.T("OPTIONS.CHANGE_COLOURS_THEME_CHOSEN"));
        Button everywhere = new Button { Content = Tr.T("OPTIONS.USE_THEME_TEXT_EVERY") };
        everywhere.Click += (_, _) => UseThemeTextEverywhere();
        StackPanel themeButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        themeButtons.Children.Add(create);
        themeButtons.Children.Add(edit);
        themeButtons.Children.Add(folder);

        return Page(Heading(Tr.T("OPTIONS.THEME")), themes, Label(Tr.T("OPTIONS.COLOURS")), _colours, _preview,
                    themeButtons,
                    Note(Tr.T("OPTIONS.COLOURS_OFFERS_READY_MADE")),
                    Heading(Tr.T("OPTIONS.TEXT_EVERY_THEME")), Label(Tr.T("OPTIONS.TEXT_SIZE")), _fontSize,
                    Label(Tr.T("OPTIONS.FONT")), _font,
                    _themeTextTitle, Label(Tr.T("OPTIONS.TEXT_SIZE")), _themeSize, Label(Tr.T("OPTIONS.FONT")),
                    _themeFont, everywhere,
                    Note(Tr.T("OPTIONS.THEME_TEXT_NOTE", ("same", SameForAll))),
                    Heading(Tr.T("OPTIONS.FORMATTING")), Label(Tr.T("OPTIONS.DATE_FORMAT")), _dateFormat,
                    Label(Tr.T("OPTIONS.TIME_FORMAT")), _timeFormat,
                    _relativeDates,
                    Heading(Tr.T("OPTIONS.DIFFS")), Label(Tr.T("OPTIONS.TAB_SIZE")), _tabSize,
                    Label(Tr.T("OPTIONS.MARKED_CHANGED_LINES")),
                    _inlineHighlight,
                    Note(Tr.T("OPTIONS.LINE_CHANGED_PART_DIFFERS")),
                    _jumpToChange, _fileGap, Label(Tr.T("OPTIONS.CODE_COLOURS")), _codeColours,
                    Note(Tr.T("OPTIONS.CODE_COLOURS_NOTE", ("follow", FollowThemeLabel))),
                    Label(Tr.T("OPTIONS.PICTURES_MARKDOWN_HTML_PREVIEWS")), _previewImages,
                    Note(Tr.T("OPTIONS.PICTURES_INTERNET_SUCH_README")),
                    Heading(Tr.T("OPTIONS.SCROLL_BARS")), _fullScrollBars,
                    Heading(Tr.T("OPTIONS.TASKBAR")), _windowsInTaskbar);
    }

    private Control PromptsPage()
    {
        StackPanel switching = new StackPanel { Spacing = 4 };
        foreach (RadioButton option in _switching)
            switching.Children.Add(option);

        return Page(Heading(Tr.T("OPTIONS.ASK_BEFORE")), _confirmRemoveRepository, _confirmDiscard, _confirmDropStash,
                    _confirmCheckout, _confirmRemoveWorktree,
                    Heading(Tr.T("OPTIONS.I_HAVE_CHANGES_SWITCH")), switching,
                    Heading(Tr.T("OPTIONS.COMMIT_MESSAGE")), _lengthWarning,
                    Heading(Tr.T("OPTIONS.WHEN_GIT_FAILS")), _gitErrors);
    }

    private Control AssistantPage()
    {
        StackPanel service = Page(Label(Tr.T("OPTIONS.ADDRESS")), _assistantEndpoint, Label(Tr.T("OPTIONS.MODEL")),
                                  _assistantModel,
                                  Label(Tr.T("OPTIONS.KEY")), _assistantKey);
        StackPanel agent = Page(Label(Tr.T("OPTIONS.COMMAND")), _assistantCommand,
                                Note(Tr.T("OPTIONS.REQUEST_GOES_COMMAND_STANDARD")));
        Button forget = new Button { Content = Tr.T("OPTIONS.FORGET_SAVED_KEY") };
        forget.Click += (_, _) =>
        {
            _forgetKey = true;
            _assistantKey.Text = string.Empty;
            forget.IsEnabled = false;
        };
        _assistantKey.Watermark = Tr.T("OPTIONS.LEAVE_EMPTY_KEEP_SAVED");

        void Update()
        {
            AssistantKind kind = (AssistantKind)Math.Max(0, _assistantKind.SelectedIndex);
            service.IsVisible = kind is AssistantKind.OpenAiCompatible or AssistantKind.Anthropic;
            forget.IsVisible = service.IsVisible;
            agent.IsVisible = kind == AssistantKind.CommandLine;
            if (kind == AssistantKind.Anthropic && (_assistantEndpoint.Text ?? string.Empty).Contains("openai"))
                _assistantEndpoint.Text = AssistantSettings.ANTHROPIC_ENDPOINT;
            string endpoint = _assistantEndpoint.Text ?? string.Empty;
            if (kind == AssistantKind.OpenAiCompatible && endpoint.Contains("anthropic"))
                _assistantEndpoint.Text = AssistantSettings.OPENAI_ENDPOINT;
        }

        _assistantKind.SelectionChanged += (_, _) => Update();
        Update();
        return Page(Heading(Tr.T("OPTIONS.AI_ASSISTANT")), _assistantKind, service, forget, agent,
                    Note(Tr.T("OPTIONS.WRITES_COMMIT_MESSAGES_STAGED")));
    }

    private Control AdvancedPage()
    {
        return Page(Heading(Tr.T("OPTIONS.WHEN_CLICKING_X_CLOSE")), _closeButton, _confirmExit,
                    Note(Tr.T("OPTIONS.TRAY_CLICK_URRAS_ICON")),
                    Heading(Tr.T("OPTIONS.UPDATES")), _checkUpdates,
                    Heading(Tr.T("OPTIONS.BACKGROUND_FETCH")), _autoFetch,
                    Note(Tr.T("OPTIONS.FETCHES_EVERY_REPOSITORY_LIST")),
                    Heading(Tr.T("OPTIONS.CHANGES")), _checkWhitespace, _hideUntracked,
                    Heading(Tr.T("OPTIONS.FILES")),
                    Note(Tr.T("OPTIONS.URRAS_KEEPS_SETTINGS_BACKUP")),
                    Links.ToFolder(Path.GetDirectoryName(AppSettings.DefaultPath) ?? AppSettings.DefaultPath,
                                   Path.GetDirectoryName(AppSettings.DefaultPath) ?? AppSettings.DefaultPath));
    }

    // Themes

    // Built-in colours first, then each theme file, with the given one chosen
    private void ListColours(string? chosen)
    {
        // Ready-made themes, then theme files; one named after a ready-made theme, Dark or Light is your version
        _listedThemes = new Dictionary<string, Urras.Core.Settings.Theme>(StringComparer.OrdinalIgnoreCase);
        foreach (string preset in ThemePresets.Names)
            _listedThemes[preset] = ThemePresets.Find(preset)!;
        foreach (Urras.Core.Settings.Theme theme in _themeStore.LoadAll())
        {
            if (theme.Name is not (Urras.Core.Settings.Theme.DARK or Urras.Core.Settings.Theme.LIGHT))
                _listedThemes[theme.Name] = theme;
        }

        List<string> names = _listedThemes.Keys.ToList();
        _colours.ItemsSource = names.Prepend(BUILT_IN_COLOURS).ToList();
        int index = chosen == null ? -1 : names.FindIndex(name => string.Equals(name, chosen,
                                                                                StringComparison.OrdinalIgnoreCase));
        _colours.SelectedIndex = index + 1;
    }

    // A new theme starts as a copy of the built-in dark or light colours, whichever look is chosen above
    private async Task NewThemeAsync()
    {
        string? name = (await Dialogs.PromptAsync(this, Tr.T("OPTIONS.NEW_THEME_2"),
                                                  Tr.T("OPTIONS.NAME_THEME")))?.Trim();
        if (string.IsNullOrEmpty(name))
            return;
        if (name is Urras.Core.Settings.Theme.DARK or Urras.Core.Settings.Theme.LIGHT or BUILT_IN_COLOURS ||
            ThemePresets.IsPreset(name) || _themeStore.Find(name) != null)
        {
            await Dialogs.ShowTextAsync(this, Tr.T("OPTIONS.NEW_THEME_2"),
                                        Tr.T("OPTIONS.THERE_ALREADY_THEME_CALLED", ("name", name)));
            return;
        }

        // A copy of the colours chosen below, or else of the built-in dark or light ones
        bool light = Array.FindIndex(_themes, radio => radio.IsChecked == true) == (int)ThemeChoice.Light;
        Urras.Core.Settings.Theme theme = (SelectedTheme() ?? Urras.Core.Settings.Theme.BuiltIn(
                                               light ? ThemeBase.Light : ThemeBase.Dark)).Copy(name);
        try
        {
            _themeStore.Save(theme);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowTextAsync(this, Tr.T("OPTIONS.NEW_THEME_2"),
                                        Tr.T("OPTIONS.COULDN_SAVE_THEME", ("exception", exception.Message)));
            return;
        }

        ListColours(name);
        await EditThemeAsync();
    }

    // Edits the chosen theme in place; built-in and ready-made ones are saved as your version of them
    private async Task EditThemeAsync()
    {
        string chosen = _colours.SelectedItem as string ?? BUILT_IN_COLOURS;
        Urras.Core.Settings.Theme theme;
        string about;
        if (chosen == BUILT_IN_COLOURS)
        {
            ThemeBase look = ChosenBase();
            theme = _themeStore.BuiltIn(look).Copy(look == ThemeBase.Light ? Urras.Core.Settings.Theme.LIGHT
                                                                           : Urras.Core.Settings.Theme.DARK);
            about = Tr.T("OPTIONS.BUILT_COLOURS_CHOICE_ABOVE", ("theme", theme.Name));
        }
        else if (ThemePresets.IsPreset(chosen))
        {
            theme = (_themeStore.Find(chosen) ?? ThemePresets.Find(chosen)!).Copy(chosen);
            about = Tr.T("OPTIONS.READY_MADE_THEME", ("chosen", chosen));
        }
        else if (_themeStore.Find(chosen) is { } custom)
        {
            theme = custom;
            about = Tr.T("OPTIONS.YOUR_THEME", ("chosen", chosen));
        }
        else
            return;

        await new ThemeEditorWindow(theme, _themeStore, about).ShowDialog<bool>(this);
        // The edited colours show in the list and the preview straight away
        ListColours(chosen == BUILT_IN_COLOURS ? null : chosen);
        ShowPreview();
    }

    private ThemeBase ChosenBase()
    {
        bool light = Array.FindIndex(_themes, radio => radio.IsChecked == true) == (int)ThemeChoice.Light;
        return light ? ThemeBase.Light : ThemeBase.Dark;
    }

    private string ThemeKey => _colours.SelectedItem as string ?? BUILT_IN_COLOURS;

    // Keeps the shown theme's own text choices, then shows the newly chosen theme's
    private void ShowThemeText()
    {
        KeepThemeText();
        _textTheme = ThemeKey;
        _themeTextTitle.Text = Tr.T("OPTIONS.TEXT_THEME_ONLY", ("textTheme", _textTheme));
        ThemeText? text = _themeText.GetValueOrDefault(_textTheme);
        TextLook.ChooseSize(_themeSize, true, text?.FontSize);
        TextLook.ChooseFont(_themeFont, _fonts, text?.FontFamily);
    }

    private void KeepThemeText()
    {
        if (_textTheme == null)
            return;
        _themeText[_textTheme] = new ThemeText
        {
            FontSize = TextLook.ChosenSize(_themeSize, true),
            FontFamily = TextLook.ChosenFont(_themeFont)
        };
    }

    // The themes with their own text, such as "Fel: 16 pt Inter", for the unsaved-changes list
    private string ThemeTextSummary()
    {
        KeepThemeText();
        List<string> own = _themeText.Where(entry => entry.Value.FontSize != null ||
                                                     !string.IsNullOrEmpty(entry.Value.FontFamily))
                                     .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                                     .Select(entry => entry.Key + ": " + Describe(entry.Value)).ToList();
        return own.Count == 0 ? "none" : string.Join(", ", own);
    }

    private static string Describe(ThemeText text)
    {
        string size = text.FontSize is { } points ? Tr.T("OPTIONS.FONT_SIZE", ("size", points)) : string.Empty;
        return (size + " " + text.FontFamily).Trim();
    }

    // This theme's text becomes the one for every theme, and every theme's own choice is cleared
    private void UseThemeTextEverywhere()
    {
        if (_themeSize.SelectedIndex > 0)
            _fontSize.SelectedIndex = _themeSize.SelectedIndex - 1;
        if (_themeFont.SelectedIndex > 0)
            _font.SelectedIndex = _themeFont.SelectedIndex;
        _themeText.Clear();
        _textTheme = null;
        ShowThemeText();
    }

    // A theme by its name in the list; the built-in entry follows the dark or light choice above
    private Urras.Core.Settings.Theme ThemeNamed(string name)
    {
        if (name != BUILT_IN_COLOURS && _listedThemes.TryGetValue(name, out Urras.Core.Settings.Theme? theme))
            return theme;
        return _themeStore.BuiltIn(ChosenBase());
    }

    private void ShowPreview()
    {
        _preview.Show(ThemeNamed(_colours.SelectedItem as string ?? BUILT_IN_COLOURS));
    }

    // The theme picked under Colours, ready-made or a file; null for the built-in colours
    private Urras.Core.Settings.Theme? SelectedTheme()
    {
        return _colours.SelectedIndex > 0 && _colours.SelectedItem is string name &&
               _listedThemes.TryGetValue(name, out Urras.Core.Settings.Theme? theme)
            ? theme
            : null;
    }

    // Saving

    private async Task LoadGitSettingsAsync()
    {
        _loadedName = await GlobalConfig.GetAsync(GlobalConfig.USER_NAME);
        _loadedEmail = await GlobalConfig.GetAsync(GlobalConfig.USER_EMAIL);
        _loadedBranch = await GlobalConfig.GetAsync(GlobalConfig.DEFAULT_BRANCH);
        _userName.Text = _loadedName;
        _userEmail.Text = _loadedEmail;
        _defaultBranch.Text = _loadedBranch;
        _loadedSigning = await GlobalConfig.GetAsync(GlobalConfig.SIGN_COMMITS);
        _loadedFormat = await GlobalConfig.GetAsync(GlobalConfig.SIGNING_FORMAT);
        _loadedKey = await GlobalConfig.GetAsync(GlobalConfig.SIGNING_KEY);
        bool signing = string.Equals(_loadedSigning, "true", StringComparison.OrdinalIgnoreCase);
        _signing.SelectedIndex = !signing ? 0 : _loadedFormat == "ssh" ? 1 : 2;
        _signingKey.Text = _loadedKey;
        _tracker.Track(GitSection, Tr.T("OPTIONS.SIGN_COMMITS"), () => Selected(_signing));
        _tracker.Track(GitSection, Tr.T("OPTIONS.SIGNING_KEY"), () => Text(_signingKey));
        _tracker.Track(GitSection, Tr.T("COMMON.NAME"), () => Text(_userName));
        _tracker.Track(GitSection, Tr.T("OPTIONS.EMAIL"), () => Text(_userEmail));
        _tracker.Track(GitSection, Tr.T("OPTIONS.DEFAULT_BRANCH"), () => Text(_defaultBranch));
    }

    private async Task SaveAsync()
    {
        _settings.GitHubClientId = _githubAppId.Text?.Trim() ?? string.Empty;
        _settings.GitLabClientId = _gitlabAppId.Text?.Trim() ?? string.Empty;
        _settings.Editor = Program(_editor, _editorPath, _editorArguments);
        _settings.Shell = Program(_shell, _shellPath, _shellArguments);

        _settings.Theme = (ThemeChoice)Array.FindIndex(_themes, radio => radio.IsChecked == true);
        _settings.DateFormat = DisplayFormats.Dates[Math.Max(0, _dateFormat.SelectedIndex)];
        _settings.TimeFormat = DisplayFormats.Times[Math.Max(0, _timeFormat.SelectedIndex)];
        _settings.RelativeDates = _relativeDates.IsChecked == true;
        _settings.TabSize = TabSizes[Math.Max(0, _tabSize.SelectedIndex)];
        _settings.Language = _language.SelectedIndex > 0 ? Languages.All[_language.SelectedIndex - 1].Code
                                                         : string.Empty;
        _settings.InlineHighlight = _inlineHighlight.SelectedIndex == 1 ? InlineHighlight.Words
                                                                        : InlineHighlight.Characters;
        _settings.JumpToFirstChange = _jumpToChange.IsChecked == true;
        _settings.CombinedFileGap = _fileGap.IsChecked == true;
        _settings.CodeColours = _codeColours.SelectedIndex > 0 ? CodeColourer.Schemes[_codeColours.SelectedIndex - 1]
                                                                : string.Empty;
        _settings.PreviewImages = (PreviewImages)Math.Max(0, _previewImages.SelectedIndex);
        _settings.FontFamily = TextLook.ChosenFont(_font) ?? string.Empty;
        _settings.FontSize = TextLook.ChosenSize(_fontSize, false) ?? AppSettings.DEFAULT_FONT_SIZE;
        KeepThemeText();
        _settings.ThemeText = _themeText.Where(entry => entry.Value.FontSize != null ||
                                                        !string.IsNullOrEmpty(entry.Value.FontFamily))
                                        .ToDictionary(entry => entry.Key, entry => entry.Value,
                                                      StringComparer.OrdinalIgnoreCase);
        _settings.CustomTheme = _colours.SelectedIndex > 0 ? _colours.SelectedItem as string : null;

        PromptSettings prompts = _settings.Prompts;
        prompts.RemovingRepositories = _confirmRemoveRepository.IsChecked == true;
        prompts.DiscardingChanges = _confirmDiscard.IsChecked == true;
        prompts.DroppingStashes = _confirmDropStash.IsChecked == true;
        prompts.CheckingOutCommits = _confirmCheckout.IsChecked == true;
        prompts.RemovingWorktrees = _confirmRemoveWorktree.IsChecked == true;
        prompts.ShowCommitLengthWarning = _lengthWarning.IsChecked == true;
        prompts.ShowingGitErrors = _gitErrors.IsChecked == true;
        prompts.SwitchingWithChanges = (BranchSwitchChanges)Math.Max(0, Array.FindIndex(_switching,
                                                                         radio => radio.IsChecked == true));

        _settings.Assistant.Kind = (AssistantKind)Math.Max(0, _assistantKind.SelectedIndex);
        _settings.Assistant.Endpoint = _assistantEndpoint.Text?.Trim() ?? string.Empty;
        _settings.Assistant.Model = _assistantModel.Text?.Trim() ?? string.Empty;
        _settings.Assistant.Command = _assistantCommand.Text?.Trim() ?? string.Empty;
        if (_forgetKey)
            await _accounts.DeleteSecretAsync(AssistantSettings.KEY_NAME);
        if (!string.IsNullOrWhiteSpace(_assistantKey.Text))
            await _accounts.SaveSecretAsync(AssistantSettings.KEY_NAME, _assistantKey.Text.Trim());

        _settings.AutoFetchMinutes = FetchIntervals[Math.Max(0, _autoFetch.SelectedIndex)];
        _settings.CheckWhitespaceBeforeCommit = _checkWhitespace.IsChecked == true;
        _settings.HideUntracked = _hideUntracked.IsChecked == true;
        _settings.CheckForUpdates = _checkUpdates.IsChecked == true;
        _settings.CloseButton = (CloseAction)Math.Max(0, _closeButton.SelectedIndex);
        _settings.ConfirmBeforeExit = _confirmExit.IsChecked == true;
        _settings.AlwaysShowScrollBars = _fullScrollBars.IsChecked == true;
        _settings.ShowWindowsInTaskbar = _windowsInTaskbar.IsChecked == true;
        _settings.DefaultForkTarget = (ForkTarget)Math.Max(0, _forkDefault.SelectedIndex);
        _settings.Save();

        // Only what changed is written to the global Git configuration
        await SaveGlobalAsync(GlobalConfig.USER_NAME, _loadedName, _userName.Text);
        await SaveGlobalAsync(GlobalConfig.USER_EMAIL, _loadedEmail, _userEmail.Text);
        await SaveGlobalAsync(GlobalConfig.DEFAULT_BRANCH, _loadedBranch, _defaultBranch.Text);
        // Off leaves signing unset unless it was on before; the key stays for turning it back on
        bool sign = _signing.SelectedIndex > 0;
        string? signSetting = sign ? "true" : _loadedSigning == null ? null : "false";
        await SaveGlobalAsync(GlobalConfig.SIGN_COMMITS, _loadedSigning, signSetting);
        if (sign)
            await SaveGlobalAsync(GlobalConfig.SIGNING_FORMAT, _loadedFormat,
                                  _signing.SelectedIndex == 1 ? "ssh" : "openpgp");
        await SaveGlobalAsync(GlobalConfig.SIGNING_KEY, _loadedKey, _signingKey.Text);
        _closeAllowed = true;
        Close(true);
    }

    private static async Task SaveGlobalAsync(string key, string? before, string? after)
    {
        if ((before ?? string.Empty) != (after?.Trim() ?? string.Empty))
            await GlobalConfig.SetAsync(key, after);
    }

    private static ProgramChoice Program(ComboBox box, TextBox path, TextBox arguments)
    {
        return new ProgramChoice
        {
            Name = box.SelectedItem as string ?? SystemShell.DEFAULT,
            Path = path.Text?.Trim() ?? string.Empty,
            Arguments = string.IsNullOrWhiteSpace(arguments.Text) ? ProgramChoice.TARGET : arguments.Text.Trim()
        };
    }

    // Building blocks

    // The system's language first, then every language by its own name; who translated it shows below
    private Control LanguagePage()
    {
        Language system = Languages.FromCulture(CultureInfo.CurrentUICulture);
        List<string> labels = new List<string> { Tr.T("OPTIONS.LANGUAGE_SYSTEM", ("language", system.Label)) };
        labels.AddRange(Languages.All.Select(language => language.Label));
        _language.ItemsSource = labels;
        _language.SelectedIndex = Languages.All.ToList().FindIndex(language => language.Code == _settings.Language) + 1;
        _language.SelectionChanged += (_, _) => ShowTranslator();
        ShowTranslator();
        _tracker.Track(LanguageSection, Tr.T("OPTIONS.INTERFACE_LANGUAGE"), () => Selected(_language));
        return Page(Heading(Tr.T("OPTIONS.INTERFACE_LANGUAGE")), _language, _translatedBy,
                    Note(Tr.T("OPTIONS.LANGUAGE_HINT")));
    }

    private Language ChosenLanguage()
    {
        return _language.SelectedIndex > 0 ? Languages.All[_language.SelectedIndex - 1]
                                           : Languages.FromCulture(CultureInfo.CurrentUICulture);
    }

    // A translation's own credit line, in its own language
    private void ShowTranslator()
    {
        string credit = Tr.Table(ChosenLanguage().Code).Get("LANGUAGE.TRANSLATED_BY") ?? string.Empty;
        _translatedBy.Text = credit;
        _translatedBy.IsVisible = credit.Length > 0;
    }

    private static StackPanel Page(params Control[] controls)
    {
        StackPanel page = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
        foreach (Control control in controls)
            page.Children.Add(control);
        return page;
    }

    private static TextBlock Heading(string text)
    {
        return new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold,
                               Margin = new Thickness(0, 10, 0, 0) };
    }

    private static TextBlock Label(string text)
    {
        return new TextBlock { Text = text, Foreground = MutedBrush };
    }

    private static TextBlock Note(string text)
    {
        return new TextBlock { Text = text, Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap };
    }

    private static CheckBox Check(string text, bool value)
    {
        return new CheckBox { Content = text, IsChecked = value };
    }

    private static RadioButton Radio(string text, string group)
    {
        return new RadioButton { Content = text, GroupName = group };
    }

    // Each editor or shell with its own icon, from the copy installed here; the space stays when there's none
    private static readonly FuncDataTemplate<string> ProgramTemplate = new FuncDataTemplate<string>((name, scope) =>
    {
        StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Image icon = new Image
        {
            Width = PROGRAM_ICON_SIZE,
            Height = PROGRAM_ICON_SIZE,
            VerticalAlignment = VerticalAlignment.Center
        };
        TextBlock label = new TextBlock { Text = name ?? string.Empty, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(icon);
        row.Children.Add(label);
        if (name != null)
            _ = ShowProgramAsync(name, icon, label);
        return row;
    });

    // The icon arrives from the background; a known program that isn't installed is dimmed, as GitHub Desktop does
    private static async Task ShowProgramAsync(string name, Image icon, TextBlock label)
    {
        icon.Source = await ProgramIcons.ForAsync(name);
        if (icon.Source != null || !ProgramIcons.IsKnown(name) || ProgramIcons.Find(name) != null)
            return;
        label.Opacity = NOT_INSTALLED_OPACITY;
        ToolTip.SetTip(label, Tr.T("OPTIONS.NOT_FOUND_WHERE_USUALLY"));
    }

    private static ComboBox Combo(IReadOnlyList<string> items, string? selected)
    {
        int index = selected == null ? 0 : items.ToList().IndexOf(selected);
        return new ComboBox
        {
            ItemsSource = items,
            SelectedIndex = Math.Max(0, index),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
    }
}
