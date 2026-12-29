using Urras.Core.Assistant;
using Urras.Core.Git;
using Urras.Core.Localization;

namespace Urras.App;

// The AI assistant: commit messages from the staged changes, explaining commits, and conflict suggestions
public partial class MainWindow
{
    private static readonly HttpClient AssistantHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };

    private void InitializeAssistant()
    {
        WriteMessageButton.Click += async (_, _) => await WriteCommitMessageAsync();
        UpdateAssistantButtons();
    }

    private void UpdateAssistantButtons()
    {
        WriteMessageButton.IsVisible = _settings.Assistant.IsOn;
    }

    private async Task<AiAssistant?> CreateAssistantAsync()
    {
        if (!_settings.Assistant.IsOn)
        {
            SetStatus(Tr.T("ASSISTANT.TURN_AI_ASSISTANT_OPTIONS"), true);
            return null;
        }

        string? key = _accounts == null ? null : await _accounts.LoadSecretAsync(AssistantSettings.KEY_NAME);
        return new AiAssistant(_settings.Assistant, key, AssistantHttp);
    }

    private async Task WriteCommitMessageAsync()
    {
        if (_repository == null || _status == null || await CreateAssistantAsync() is not { } assistant)
            return;

        if (_status.Staged.Count == 0)
        {
            SetStatus(Tr.T("ASSISTANT.STAGE_CHANGES_MESSAGE_SHOULD"), true);
            return;
        }

        if ((!string.IsNullOrWhiteSpace(SummaryBox.Text) || !string.IsNullOrWhiteSpace(DescriptionBox.Text)) &&
            !await Dialogs.ConfirmAsync(this, Tr.T("ASSISTANT.WRITE_MESSAGE"), Tr.T("ASSISTANT.REPLACE_QUESTION"),
                                        Tr.T("ASSISTANT.REPLACE")))
            return;

        WriteMessageButton.IsEnabled = false;
        SetStatus(Tr.T("ASSISTANT.ASKING_AI_ASSISTANT_MESSAGE"), false);
        try
        {
            string diff = await _repository.GetCombinedDiffAsync(_status.Staged, true);
            string? template = await _repository.GetCommitTemplateAsync();
            string answer = AssistantPrompts.Unfence(await assistant.AskAsync(
                AssistantPrompts.CommitMessageInstructions(template),
                AssistantPrompts.CommitMessageInput(diff, _history.Select(commit => commit.Subject))));

            string[] parts = answer.Replace("\r\n", "\n").Split('\n', 2);
            SummaryBox.Text = parts[0].Trim();
            DescriptionBox.Text = parts.Length > 1 ? parts[1].Trim('\n') : string.Empty;
            SetStatus(Tr.T("ASSISTANT.MESSAGE_WRITTEN_CHECK_BEFORE"), false);
        }
        catch (AssistantException exception)
        {
            SetStatus(exception.Message, true);
        }
        finally
        {
            WriteMessageButton.IsEnabled = true;
        }
    }

    private async Task ExplainCommitAsync(CommitInfo commit)
    {
        if (_repository == null || await CreateAssistantAsync() is not { } assistant)
            return;

        SetStatus(Tr.T("ASSISTANT.ASKING_AI_ASSISTANT_ABOUT", ("commit", commit.ShortHash)), false);
        try
        {
            string diff = await _repository.GetCommitDiffAsync(commit.Hash);
            string answer = await assistant.AskAsync(AssistantPrompts.EXPLAIN_INSTRUCTIONS,
                                                     "Commit " + commit.ShortHash + ": " + commit.Subject + "\n\n" +
                                                     diff);
            SetStatus(Tr.T("MAIN.READY"), false);
            await Dialogs.ShowTextAsync(this, Tr.T("ASSISTANT.ABOUT", ("commit", commit.ShortHash)), answer);
        }
        catch (AssistantException exception)
        {
            SetStatus(exception.Message, true);
        }
    }

    // A few lines either side give the assistant enough context without sending the whole file
    private async Task<string?> SuggestConflictAsync(string path, ConflictFile file, ConflictBlock block)
    {
        if (await CreateAssistantAsync() is not { } assistant)
            return null;

        const int CONTEXT_LINES = 10;
        int index = file.Blocks.IndexOf(block);
        IEnumerable<string> before = index > 0 ? (file.Blocks[index - 1].Common ?? new List<string>())
                                                 .TakeLast(CONTEXT_LINES) : Array.Empty<string>();
        IEnumerable<string> after = index + 1 < file.Blocks.Count
            ? (file.Blocks[index + 1].Common ?? new List<string>()).Take(CONTEXT_LINES)
            : Array.Empty<string>();
        try
        {
            string answer = await assistant.AskAsync(AssistantPrompts.CONFLICT_INSTRUCTIONS,
                                                     AssistantPrompts.ConflictInput(path, block, before, after));
            return AssistantPrompts.Unfence(answer);
        }
        catch (AssistantException exception)
        {
            SetStatus(exception.Message, true);
            return null;
        }
    }
}
