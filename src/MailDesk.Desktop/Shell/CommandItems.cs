using CommunityToolkit.Mvvm.Input;
using MailDesk.DesignSystem.Mail;
using MailDesk.Presentation.Commands;

namespace MailDesk.Desktop.Shell;

/// <summary>把命令變成元件要的動作項目。內容不會變，可用性改變時由呼叫端重新產生。</summary>
internal static class CommandItems
{
    public static CommandItem For(ShellContext context, string commandId, string? detail = null)
    {
        CommandDefinition definition = context.Commands.Registry.Get(commandId);
        CommandAvailability availability = context.Commands.GetAvailability(commandId);
        return new CommandItem
        {
            Id = commandId,
            Label = definition.Title,
            Icon = definition.Icon,
            Detail = detail,
            UnavailableReason = availability.IsAvailable ? null : availability.Reason,
            Command = new RelayCommand(() => context.Execute(commandId)),
        };
    }

    public static CommandItem[] For(ShellContext context, IEnumerable<string> commandIds) =>
        [.. commandIds.Select(id => For(context, id))];
}
