using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Urras.Core.Git;
using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.App;

// With nothing to commit, the diff area suggests what to do next: propose the branch, push or pull, open it elsewhere
public partial class MainWindow
{
    private const double SUGGESTION_GAP = 16;
    private const double SUGGESTION_TITLE_SIZE = 26;
    private const double MUTED_OPACITY = 0.7;

    // The default branch, learned in the background; a pull request isn't offered from it
    private string? _knownDefaultBranch;
    private string? _knownDefaultFor;

    private void UpdateNoChanges()
    {
        bool nothing = _repository != null && _status != null && _status.Unstaged.Count == 0 &&
                       _status.Staged.Count == 0;
        NoChangesPanel.IsVisible = nothing;
        if (!nothing)
            return;

        DiffHint.IsVisible = false;
        if (_knownDefaultFor != _repository!.Path)
            _ = LearnDefaultBranchAsync(_repository);
        ShowSuggestions(_status!);
    }

    private async Task LearnDefaultBranchAsync(GitRepository repository)
    {
        _knownDefaultFor = repository.Path;
        string branch = await repository.GetDefaultBranchAsync();
        if (!ReferenceEquals(repository, _repository))
            return;
        _knownDefaultBranch = branch;
        if (NoChangesPanel.IsVisible && _status != null)
            ShowSuggestions(_status);
    }

    private void ShowSuggestions(RepositoryStatus status)
    {
        NoChangesCards.Children.Clear();
        NoChangesCards.Children.Add(new TextBlock { Text = Tr.T("NO_CHANGES.NO_LOCAL_CHANGES"),
                                                   FontSize = SUGGESTION_TITLE_SIZE });
        NoChangesCards.Children.Add(new TextBlock
        {
            Text = Tr.T("NO_CHANGES.NOTHING_COMMIT_HERE_SOME"),
            Opacity = MUTED_OPACITY,
            TextWrapping = TextWrapping.Wrap
        });

        string? branch = status.IsDetached ? null : status.Branch;
        string remote = SyncState.Remote(status.Upstream) ?? RemoteIdentity.ORIGIN;
        bool onDefault = branch != null && branch == _knownDefaultBranch;
        if (branch != null && status.Upstream == null && _hasRemote)
            AddSuggestion(Tr.T("NO_CHANGES.PUBLISH_YOUR_BRANCH"),
                          Tr.T("NO_CHANGES.BRANCH_ONLY_HERE", ("branch", branch)), Tr.T("NO_CHANGES.PUBLISH_BRANCH"),
                          () => RunSyncAsync(SyncKind.Publish), true);
        else if (status.Ahead > 0)
            AddSuggestion(Tr.T("NO_CHANGES.PUSH_YOUR_COMMITS", ("remote", remote)),
                          Tr.T("NO_CHANGES.AHEAD", ("commits", Commits(status.Ahead)), ("branch", branch),
                               ("remote", remote)), Tr.T("NO_CHANGES.PUSH_BUTTON", ("remote", remote)),
                               () => RunSyncAsync(SyncKind.Push), true);
        if (status.Behind > 0)
            AddSuggestion(Tr.T("NO_CHANGES.PULL", ("remote", remote)),
                          Tr.T("NO_CHANGES.BEHIND", ("commits", Commits(status.Behind)), ("remote", remote)),
                          Tr.T("NO_CHANGES.PULL_BUTTON", ("remote", remote)), () => RunSyncAsync(SyncKind.Pull),
                          status.Ahead == 0);
        if (branch != null && status.Upstream != null && !onDefault && _knownDefaultBranch != null)
            AddSuggestion(Tr.T("NO_CHANGES.CREATE_PULL_TITLE"),
                          Tr.T("NO_CHANGES.PUBLISHED_PROPOSE", ("branch", branch)),
                          Tr.T("NO_CHANGES.CREATE_PULL"), OpenNewPullRequestAsync,
                          status.Ahead == 0 && status.Behind == 0);

        string folder = _repository!.Path;
        AddSuggestion(Tr.T("NO_CHANGES.OPEN_REPOSITORY", ("editorName", EditorName)), Tr.T("NO_CHANGES.CHANGE_EDITOR"),
                      Tr.T("NO_CHANGES.OPEN_IN", ("editorName", EditorName)),
                      () => Report(SystemShell.OpenInEditor(_settings.Editor, folder)), false);
        AddSuggestion(Tr.T("NO_CHANGES.SEE_FILES_FILE_EXPLORER"), null, Tr.T("NO_CHANGES.SHOW_FILE_EXPLORER"),
                      () => Report(SystemShell.OpenFolder(folder)), false);
        if (ViewOnlineButton.IsVisible && ViewOnlineButton.Content is string view)
            AddSuggestion(Tr.T("NO_CHANGES.OPEN_REPOSITORY_PAGE_YOUR"), null, view,
                          () => ViewOnlineAsync(folder, false), false);
    }

    private static string Commits(int count)
    {
        return Tr.Count("NO_CHANGES.COMMITS", count);
    }

    // One suggestion: what and why on the left, the button on the right; the main one stands out
    private void AddSuggestion(string title, string? detail, string action, Func<Task> run, bool main)
    {
        StackPanel text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        if (detail != null)
            text.Children.Add(new TextBlock
            {
                Text = detail,
                Opacity = MUTED_OPACITY,
                TextWrapping = TextWrapping.Wrap
            });

        Button button = new Button
        {
            Content = action,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(SUGGESTION_GAP, 0, 0, 0)
        };
        if (main)
            button.Classes.Add("accent");
        button.Click += async (_, _) => await run();

        DockPanel row = new DockPanel();
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(text);
        NoChangesCards.Children.Add(new Border
        {
            Classes = { "card" },
            Child = row,
            Padding = new Thickness(SUGGESTION_GAP)
        });
    }
}
