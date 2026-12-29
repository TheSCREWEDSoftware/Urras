using Avalonia.Controls;
using Urras.Core.Commands;
using Urras.Core.Git;
using Urras.Core.Localization;

namespace Urras.App;

// Custom commands: the Commands… list in the Branch menu, and entries in the file and commit menus
public partial class MainWindow
{
    private async Task ManageCommandsAsync()
    {
        List<CustomCommand> commands = _settings.CustomCommands;
        string label = commands.Count == 0
            ? Tr.T("COMMANDS.NO_COMMANDS_ADD_ONE")
            : Tr.T("COMMANDS.YOUR_COMMANDS_REPOSITORY_COMMANDS");
        (CustomCommand? command, string? action) = await Dialogs.ListActionsAsync(
            this, Tr.T("COMMANDS.COMMANDS"), label, commands, "ACTION.RUN", "ACTION.ADD", "ACTION.EDIT",
            "ACTION.REMOVE", "ACTION.MOVE_UP");

        switch (action)
        {
            case "ACTION.RUN" when command != null:
                await RunCustomCommandAsync(command, CurrentContext());
                break;
            case "ACTION.ADD":
            {
                if (await Dialogs.CustomCommandAsync(this, null) is { } added)
                {
                    commands.Add(added);
                    _settings.Save();
                }

                break;
            }
            case "ACTION.EDIT" when command != null:
            {
                if (await Dialogs.CustomCommandAsync(this, command) is { } edited)
                {
                    commands[commands.IndexOf(command)] = edited;
                    _settings.Save();
                }

                break;
            }
            case "ACTION.REMOVE" when command != null:
            {
                commands.Remove(command);
                _settings.Save();
                break;
            }
            case "ACTION.MOVE_UP" when command != null && commands.IndexOf(command) > 0:
            {
                int index = commands.IndexOf(command);
                (commands[index - 1], commands[index]) = (commands[index], commands[index - 1]);
                _settings.Save();
                break;
            }
            default:
                return;
        }

        if (action is not "ACTION.RUN")
            await ManageCommandsAsync();
    }

    private CommandContext CurrentContext(string? file = null, string? commit = null)
    {
        return new CommandContext(_repository?.Path ?? string.Empty, _status?.Branch, file, commit);
    }

    // Adds the user's commands for this kind of item to a context menu
    private void AddCustomCommandItems(ContextMenu menu, CommandScope scope, CommandContext context)
    {
        List<CustomCommand> commands = _settings.CustomCommands.Where(command => command.Scope == scope).ToList();
        if (commands.Count == 0 || _repository == null)
            return;

        menu.Items.Add(new Separator());
        foreach (CustomCommand command in commands)
            AddMenuItem(menu, command.Name, () => RunCustomCommandAsync(command, context));
    }

    private async Task RunCustomCommandAsync(CustomCommand command, CommandContext context)
    {
        if (_repository == null)
            return;

        List<string> missing = command.MissingValues(context).ToList();
        if (missing.Count > 0)
        {
            IEnumerable<string> needed = missing.Select(value => value switch
            {
                "branch" => Tr.T("COMMANDS.A_BRANCH"),
                "file" => Tr.T("COMMANDS.A_FILE"),
                _ => Tr.T("COMMANDS.A_COMMIT")
            });
            SetStatus(Tr.T("COMMANDS.NEEDS", ("command", command.Name),
                           ("missing", string.Join(Tr.T("COMMANDS.AND"), needed))), true);
            return;
        }

        if (command.Confirm && !await Dialogs.ConfirmAsync(this, command.Name,
                                                           Tr.T("COMMANDS.RUN_QUESTION", ("program", command.Program),
                                                                ("arguments",
                                                                 string.Join(' ', command.ExpandArguments(context)))),
                                                                 Tr.T("ACTION.RUN")))
            return;

        SetStatus(Tr.T("COMMANDS.RUNNING", ("command", command.Name)), false);
        CommandResult result = await CommandRunner.RunAsync(command, context);
        AppendLog(command.Program + " " + string.Join(' ', command.ExpandArguments(context)),
                  new GitResult(result.ExitCode, result.Output, string.Empty));
        SetStatus(result.Success ? Tr.T("COMMANDS.FINISHED",
                                        ("command", command.Name)) : Tr.T("COMMANDS.FAILED_EXIT_CODE",
                                                                          ("command", command.Name),
                                                                          ("code", result.ExitCode)), !result.Success);
        if (result.Output.Length > 0)
            await Dialogs.ShowTextAsync(this, command.Name, result.Output);
        await RefreshAsync();
    }
}
