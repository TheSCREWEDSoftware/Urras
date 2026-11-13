using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Urras.Core.Git;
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
        NoChangesCards.Children.Add(new TextBlock { Text = "No local changes", FontSize = SUGGESTION_TITLE_SIZE });
        NoChangesCards.Children.Add(new TextBlock
        {
            Text = "Nothing to commit here. Some things you may want to do next:",
            Opacity = MUTED_OPACITY,
            TextWrapping = TextWrapping.Wrap
        });

        string? branch = status.IsDetached ? null : status.Branch;
        string remote = SyncState.Remote(status.Upstream) ?? RemoteIdentity.ORIGIN;
        bool onDefault = branch != null && branch == _knownDefaultBranch;
        if (branch != null && status.Upstream == null && _hasRemote)
            AddSuggestion("Publish your branch", "The branch " + branch + " is only on this computer. Publish it to " +
                          "share it and propose it.", "Publish branch", () => RunSyncAsync(SyncKind.Publish), true);
        else if (status.Ahead > 0)
            AddSuggestion("Push your commits to " + remote, Commits(status.Ahead) + " on " + branch + " not on " +
                          remote + " yet.", "Push " + remote, () => RunSyncAsync(SyncKind.Push), true);
        if (status.Behind > 0)
            AddSuggestion("Pull from " + remote, Commits(status.Behind) + " on " + remote + " not here yet.",
                          "Pull " + remote, () => RunSyncAsync(SyncKind.Pull), status.Ahead == 0);
        if (branch != null && status.Upstream != null && !onDefault && _knownDefaultBranch != null)
            AddSuggestion("Create a pull request from your current branch", "The branch " + branch + " is " +
                          "published. Propose it to review and talk about the changes. (Branch menu or Ctrl+R)",
                          "Create pull request", OpenNewPullRequestAsync, status.Ahead == 0 && status.Behind == 0);

        string folder = _repository!.Path;
        AddSuggestion("Open the repository in " + EditorName, "Change the editor in Options.", "Open in " + EditorName,
                      () => Report(SystemShell.OpenInEditor(_settings.Editor, folder)), false);
        AddSuggestion("See the files in the file explorer", null, "Show in file explorer",
                      () => Report(SystemShell.OpenFolder(folder)), false);
        if (ViewOnlineButton.IsVisible && ViewOnlineButton.Content is string view)
            AddSuggestion("Open the repository's page in your browser", null, view,
                          () => ViewOnlineAsync(folder, false), false);
    }

    private static string Commits(int count)
    {
        return count == 1 ? "1 commit" : count + " commits";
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
