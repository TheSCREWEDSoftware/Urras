using Urras.Core.Git;
using Urras.Core.Localization;

namespace Urras.App;

// Git LFS from the Branch menu: files, tracked patterns, downloading and locks
public partial class MainWindow
{
    private async Task ManageLfsAsync()
    {
        if (_repository == null)
            return;

        if (!await GitRepository.IsLfsInstalledAsync())
        {
            await Dialogs.ShowTextAsync(this, Tr.T("LFS.GIT_LFS"),
                                        Tr.T("LFS.NOT_INSTALLED"));
            return;
        }

        List<string> patterns = await _repository.GetLfsPatternsAsync();
        List<LfsFile> files = await _repository.GetLfsFilesAsync();
        string label = patterns.Count == 0
            ? Tr.T("LFS.NO_FILE_TYPES_STORED")
            : Tr.T("LFS.TRACKED_FILES_STORED_LFS", ("patterns", string.Join(", ", patterns)));
        (LfsFile? file, string? action) = await Dialogs.ListActionsAsync(
            this, Tr.T("LFS.GIT_LFS"), label, files, "ACTION.DOWNLOAD_FILES", "ACTION.TRACK_PATTERN",
            "ACTION.STOP_TRACKING", "ACTION.LOCK",
            "ACTION.LOCKS", "ACTION.SET_UP_LFS_HERE");

        switch (action)
        {
            case "ACTION.DOWNLOAD_FILES":
                await RunGitAsync(Tr.T("LFS.DOWNLOADING_LFS_FILES"), repository => repository.LfsPullAsync(),
                                  Tr.T("LFS.LFS_FILES_DOWNLOADED"));
                break;
            case "ACTION.TRACK_PATTERN":
            {
                string? pattern = await Dialogs.PromptAsync(this, Tr.T("LFS.TRACK"),
                                                            Tr.T("LFS.FILES_TO_STORE"));
                if (pattern != null)
                    await RunGitAsync(Tr.T("LFS.TRACKING", ("pattern", pattern)),
                                      repository => repository.LfsTrackAsync(pattern),
                                      Tr.T("LFS.TRACKING_COMMIT_GITATTRIBUTES_SHARE", ("pattern", pattern)));
                break;
            }
            case "ACTION.STOP_TRACKING" when patterns.Count > 0:
            {
                string? untrack = await Dialogs.ChooseAsync(this, Tr.T("LFS.STOP_TRACKING"), "Pattern:", patterns);
                if (untrack != null)
                    await RunGitAsync(Tr.T("LFS.UNTRACKING", ("pattern", untrack)),
                                      repository => repository.LfsUntrackAsync(untrack),
                                      Tr.T("LFS.NO_LONGER_TRACKING", ("pattern", untrack)));
                break;
            }
            case "ACTION.LOCK" when file != null:
                await RunGitAsync(Tr.T("LFS.LOCKING", ("file", file.Path)),
                                  repository => repository.LfsLockAsync(file.Path),
                                  Tr.T("LFS.LOCKED", ("file", file.Path)));
                break;
            case "ACTION.LOCKS":
                await ManageLfsLocksAsync();
                break;
            case "ACTION.SET_UP_LFS_HERE":
                await RunGitAsync(Tr.T("LFS.SETTING_UP_LFS"), repository => repository.SetUpLfsAsync(),
                                  Tr.T("LFS.LFS_SET_UP_REPOSITORY"));
                break;
            default:
                break;
        }
    }

    private async Task ManageLfsLocksAsync()
    {
        if (_repository == null)
            return;

        (List<LfsLock> locks, string? error) = await _repository.GetLfsLocksAsync();
        string label = error != null ? Tr.T("LFS.COULDN_ASK_SERVER_LOCKS", ("error", FirstLine(error)))
                       : locks.Count == 0 ? Tr.T("LFS.NO_FILES_LOCKED") : Tr.T("LFS.LOCKED_FILES");
        (LfsLock? fileLock, string? action) = await Dialogs.ListActionsAsync(this, Tr.T("LFS.LOCKS"), label, locks,
                                                                             "ACTION.UNLOCK", "ACTION.FORCE_UNLOCK");
        if (fileLock == null || action == null)
            return;

        bool force = action == "ACTION.FORCE_UNLOCK";
        if (force && !await Dialogs.ConfirmAsync(this, Tr.T("LFS.FORCE_UNLOCK"),
                                                 Tr.T("LFS.REMOVE_LOCK", ("owner", fileLock.Owner),
                                                      ("file", fileLock.Path)),
                                                 Tr.T("LFS.FORCE_UNLOCK")))
            return;

        await RunGitAsync(Tr.T("LFS.UNLOCKING", ("file", fileLock.Path)),
                          repository => repository.LfsUnlockAsync(fileLock.Path, force),
                          Tr.T("LFS.UNLOCKED", ("file", fileLock.Path)));
    }
}
