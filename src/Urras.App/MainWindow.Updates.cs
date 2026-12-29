using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// At each start Urras asks GitHub for its releases: a required one has to be installed, a newer one is offered
public partial class MainWindow
{
    // A moment after opening, so the check never slows the start
    private static readonly TimeSpan UPDATE_DELAY = TimeSpan.FromSeconds(5);
    private static readonly HttpClient UpdateHttp = new HttpClient();
    private List<Release>? _releases;

    private void InitializeUpdates()
    {
        UpdateButton.Click += async (_, _) => await ShowReleaseNotesAsync(false);
        UpdatesItem.Click += async (_, _) => await CheckForUpdatesAsync(true);
        ShortcutsItem.Click += async (_, _) => await Dialogs.ShortcutsAsync(this);
        Opened += async (_, _) =>
        {
            await Task.Delay(UPDATE_DELAY);
            await CheckForUpdatesAsync(false);
        };
    }

    // asked: from the Help menu, so the releases always show; at start only a newer or required one does
    private async Task CheckForUpdatesAsync(bool asked)
    {
        List<Release>? releases = await UpdateCheck.ReleasesAsync(UpdateHttp, AppVersion());
        _settings.LastUpdateCheck = DateTimeOffset.Now;
        _settings.Save();
        if (releases != null)
            _releases = releases;
        List<Release> newer = UpdateCheck.Newer(_releases ?? new List<Release>(), AppVersion());
        UpdateButton.IsVisible = newer.Count > 0 && (asked || _settings.CheckForUpdates);
        if (newer.Count > 0)
        {
            UpdateButton.Content = Tr.T("UPDATES.OUT", ("app", UpdateCheck.APP), ("version", newer[0].Version));
            Avalonia.Controls.ToolTip.SetTip(UpdateButton, Tr.T("UPDATES.SEE_WHATS_NEW"));
        }

        // A required version is asked for whatever the setting, as this one shouldn't be used any more
        if (newer.Any(release => release.Mandatory))
        {
            await ShowReleaseNotesAsync(true);
            return;
        }

        if (asked)
        {
            await ShowReleaseNotesAsync(false, releases == null);
            return;
        }

        if (newer.Count > 0 && _settings.CheckForUpdates && !_settings.UpdateNoticeAsked)
            await AskAboutNoticesAsync(newer[0]);
    }

    // The first time a newer version is found: keep telling, or only when Help › Check for updates is used
    private async Task AskAboutNoticesAsync(Release newer)
    {
        int choice = await Dialogs.PickActionAsync(this, Tr.T("UPDATES.ASK_TITLE"),
                                                   Tr.T("UPDATES.ASK_TEXT", ("app", UpdateCheck.APP),
                                                        ("version", newer.Version)),
                                                   null, Tr.T("UPDATES.ASK_YES"), Tr.T("UPDATES.ASK_NO"));
        if (choice < 0)
            return;
        _settings.UpdateNoticeAsked = true;
        _settings.CheckForUpdates = choice == 0;
        _settings.Save();
        UpdateButton.IsVisible = _settings.CheckForUpdates;
    }

    // unreachable: GitHub didn't answer this time, so what was found before is shown with that said
    private async Task ShowReleaseNotesAsync(bool required, bool unreachable = false)
    {
        ReleaseNotesWindow window = new ReleaseNotesWindow(AppVersion(), unreachable ? null : _releases,
                                                           _settings.LastUpdateCheck, required, OpenPage);
        UpdateChoice choice = await window.ShowDialog<UpdateChoice>(this);
        if (!required)
            return;

        // Update now opens the download; either way this version closes, as it shouldn't be used any more
        if (choice == UpdateChoice.UpdateNow &&
            UpdateCheck.Newer(_releases ?? new List<Release>(), AppVersion()).FirstOrDefault() is { } latest)
            OpenPage(latest.Url);
        _exiting = true;
        Close();
    }

    private void OpenPage(string url)
    {
        if (SystemShell.OpenUrl(url) is { } problem)
            SetStatus(problem, true);
    }

    // A second start asked this Urras to come forward
    public void BringForward()
    {
        if (WindowState == Avalonia.Controls.WindowState.Minimized)
            WindowState = Avalonia.Controls.WindowState.Normal;
        Show();
        Activate();
        HideTrayIcon();
    }
}
