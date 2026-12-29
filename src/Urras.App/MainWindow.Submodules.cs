using Urras.Core.Git;
using Urras.Core.Localization;

namespace Urras.App;

// A submodule says whose it is, and whether it can be edited: pinned at a commit it isn't on a branch
public partial class MainWindow
{
    private const int SHORT_HASH = 7;
    private SubmoduleParent? _submoduleParent;
    private string? _submoduleBranch;

    private void InitializeSubmoduleBanner()
    {
        SubmoduleBranchButton.Click += async (_, _) => await SwitchSubmoduleToBranchAsync();
        SubmoduleParentButton.Click += async (_, _) =>
        {
            if (_submoduleParent is { } parent)
                await AddAndOpenRepositoryAsync(parent.Path);
        };
    }

    private async Task ShowSubmoduleAsync(RepositoryStatus status)
    {
        _submoduleParent = _repository == null ? null : SubmoduleParent.Find(_repository.Path);
        SubmoduleBanner.IsVisible = _submoduleParent != null;
        if (_submoduleParent is not { } parent || _repository == null)
            return;

        SubmoduleParentButton.Content = Tr.T("SUBMODULE.OPEN_PARENT", ("parent", parent.Name));
        SubmoduleBranchButton.IsVisible = status.IsDetached;
        if (!status.IsDetached)
        {
            SubmoduleText.Text = Tr.T("SUBMODULE.ON_BRANCH", ("parent", parent.Name), ("path", parent.ModulePath),
                                      ("branch", status.Branch ?? "?"));
            return;
        }

        string commit = status.HeadCommit is { Length: > SHORT_HASH } head ? head[..SHORT_HASH]
                                                                          : status.HeadCommit ?? "?";
        _submoduleBranch = parent.Branch ?? await _repository.GetDefaultBranchAsync();
        SubmoduleText.Text = Tr.T("SUBMODULE.PINNED", ("parent", parent.Name), ("path", parent.ModulePath),
                                  ("commit", commit), ("branch", _submoduleBranch));
        SubmoduleBranchButton.Content = Tr.T("SUBMODULE.SWITCH", ("branch", _submoduleBranch));
    }

    // git switch makes a local branch tracking origin's when there isn't one yet
    private async Task SwitchSubmoduleToBranchAsync()
    {
        if (_submoduleBranch is not { } branch)
            return;
        await RunGitAsync(Tr.T("SUBMODULE.SWITCHING", ("branch", branch)),
                          repository => repository.SwitchAsync(branch),
                          Tr.T("SUBMODULE.SWITCHED", ("branch", branch)));
    }
}
