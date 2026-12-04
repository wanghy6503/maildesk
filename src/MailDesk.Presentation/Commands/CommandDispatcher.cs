using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Commands;

/// <summary>
/// 依工作脈絡計算命令的可用性並執行命令。快捷鍵、選單、命令列與命令面板都經由這裡執行，
/// 所以可用性只取決於作用對象與帳號狀態，與畫面上有沒有對應的按鈕無關。
/// </summary>
public sealed class CommandDispatcher(CommandRegistry registry, ICommandContext context)
{
    private readonly StringTable _text = StringTable.For<CommandStrings>();

    public CommandRegistry Registry => registry;

    public CommandAvailability GetAvailability(string commandId) => Evaluate(registry.Get(commandId), null, out _);

    /// <summary>
    /// 以指定的作用對象計算可用性，不問工作脈絡；作用在單一列的快速動作用它，
    /// 帳號狀態與其他原因的判斷與一般的可用性完全相同。
    /// </summary>
    public CommandAvailability GetAvailability(string commandId, CommandTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Evaluate(registry.Get(commandId), target, out _);
    }

    /// <summary>命令可用時執行它；不可用時不執行。回傳執行前的可用性，不可用時附帶原因。</summary>
    public CommandAvailability Execute(string commandId)
    {
        CommandAvailability availability = Evaluate(registry.Get(commandId), null, out CommandTarget? target);
        if (availability.IsAvailable)
        {
            registry.FindExecutor(commandId)!(target);
        }

        return availability;
    }

    /// <summary>
    /// 先判斷帳號狀態再判斷作用對象：沒有可操作的帳號時，選取任何東西都不會讓郵件操作變得可用，
    /// 這時候說明帳號的原因才對使用者有用。兩者都通過之後才問工作脈絡有沒有其他原因，
    /// 因為那些原因通常需要作用對象。沒有執行者的命令一律不可用，按下去不會毫無反應。
    /// </summary>
    private CommandAvailability Evaluate(CommandDefinition definition, CommandTarget? given, out CommandTarget? target)
    {
        target = null;
        if (definition.IsMailOperation)
        {
            switch (context.AccountState)
            {
                case MailAccountState.NoAccounts:
                    return CommandAvailability.Unavailable(_text["Unavailable.NoAccounts"]);
                case MailAccountState.SampleData:
                    return CommandAvailability.Unavailable(_text["Unavailable.SampleData"]);
            }
        }

        if (definition.TargetKind != CommandTargetKind.None)
        {
            target = given ?? context.GetTarget(definition.TargetKind);
            if (target is null)
            {
                return CommandAvailability.Unavailable(_text[MissingTargetReason(definition.TargetKind)]);
            }
        }

        if (context.FindUnavailableReason(definition.Id, target) is { } reason)
        {
            return CommandAvailability.Unavailable(reason);
        }

        return registry.FindExecutor(definition.Id) is null
            ? CommandAvailability.Unavailable(_text["Unavailable.NotProvided"])
            : CommandAvailability.Available;
    }

    private static string MissingTargetReason(CommandTargetKind kind) => kind switch
    {
        CommandTargetKind.SelectedConversations => "Unavailable.SelectConversations",
        CommandTargetKind.SingleConversation => "Unavailable.SelectSingleConversation",
        CommandTargetKind.SingleMessage => "Unavailable.SelectMessage",
        CommandTargetKind.Folder => "Unavailable.SelectFolder",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Commands without a target never lack one."),
    };
}
