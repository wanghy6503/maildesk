namespace MailDesk.Presentation.Commands;

/// <summary>
/// 一個選單、右鍵選單或命令列的定義：命令識別字與分隔線的有序清單。項目的標題、圖示、快捷鍵文字與可用性
/// 都在展開時取自登錄表與目前的綁定，不在定義中重複保存。
/// </summary>
public sealed class CommandMenu(IReadOnlyList<string> entries)
{
    /// <summary>代表分隔線的項目；命令識別字不會是這個值。</summary>
    public const string Separator = "-";

    public IReadOnlyList<string> Entries { get; } = entries;

    /// <summary>
    /// 取代命令標題的文字，鍵是命令識別字。切換類的命令在選單中說的是這一次會做什麼
    /// （例如「移除星號」），而不是命令本身的標題；沒有列出的命令用登錄表中的標題。
    /// </summary>
    public IReadOnlyDictionary<string, string> Titles { get; init; } = new Dictionary<string, string>();

    /// <summary>以此刻的可用性展開成項目。選單每次開啟時展開一次，可用性才會是當下的結果。</summary>
    public IReadOnlyList<CommandMenuItem> Expand(CommandDispatcher commands, Keymap keymap)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(keymap);
        return
        [
            .. Entries.Select(entry => entry == Separator
                ? CommandMenuItem.Separator
                : new CommandMenuCommand(
                    commands,
                    commands.Registry.Get(entry),
                    Titles.GetValueOrDefault(entry),
                    keymap.ShortcutText(entry),
                    commands.GetAvailability(entry))),
        ];
    }
}

/// <summary>展開後的選單項目：命令或分隔線。</summary>
public abstract class CommandMenuItem
{
    public static CommandMenuItem Separator { get; } = new CommandMenuSeparator();
}

public sealed class CommandMenuSeparator : CommandMenuItem;

/// <summary>
/// 選單中的一個命令。不可用的命令仍然出現在選單中並顯示為停用，可以用鍵盤到達並取得原因，但不會被執行。
/// </summary>
public sealed class CommandMenuCommand : CommandMenuItem
{
    private readonly CommandDispatcher _commands;

    internal CommandMenuCommand(CommandDispatcher commands, CommandDefinition definition, string? title, string shortcutText, CommandAvailability availability)
    {
        _commands = commands;
        CommandId = definition.Id;
        Title = title ?? definition.Title;
        Icon = definition.Icon;
        ShortcutText = shortcutText;
        IsAvailable = availability.IsAvailable;
        UnavailableReason = availability.Reason;
    }

    public string CommandId { get; }

    public string Title { get; }

    public string? Icon { get; }

    /// <summary>第一個生效的按鍵；沒有綁定時是空字串。</summary>
    public string ShortcutText { get; }

    public bool IsAvailable { get; }

    public string? UnavailableReason { get; }

    /// <summary>以執行當下的可用性執行；不可用時不執行並回傳原因。</summary>
    public CommandAvailability Execute() => _commands.Execute(CommandId);
}
