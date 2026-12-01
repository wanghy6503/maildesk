namespace MailDesk.Presentation.Commands;

/// <summary>
/// 所有命令的單一登錄表：快捷鍵、選單、命令列與命令面板都從這裡取得命令。
/// 定義在建立時決定；執行者由擁有該功能的模組在應用程式組裝時綁定到識別字。
/// </summary>
public sealed class CommandRegistry
{
    private readonly Dictionary<string, CommandDefinition> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action<CommandTarget?>> _executors = new(StringComparer.Ordinal);

    public CommandRegistry(IEnumerable<CommandDefinition> definitions)
    {
        All = [.. definitions];
        foreach (CommandDefinition definition in All)
        {
            if (!_definitions.TryAdd(definition.Id, definition))
            {
                throw new ArgumentException($"The command '{definition.Id}' is defined more than once.", nameof(definitions));
            }
        }
    }

    /// <summary>所有命令，依登錄的順序。</summary>
    public IReadOnlyList<CommandDefinition> All { get; }

    public bool Contains(string commandId) => _definitions.ContainsKey(commandId);

    public CommandDefinition Get(string commandId) =>
        _definitions.TryGetValue(commandId, out CommandDefinition? definition)
            ? definition
            : throw new KeyNotFoundException($"The command '{commandId}' is not registered.");

    /// <summary>依分類分組；分類依第一個命令出現的順序排列。</summary>
    public IReadOnlyList<CommandCategory> GroupByCategory() =>
        [.. All.GroupBy(definition => definition.Category, StringComparer.Ordinal)
            .Select(group => new CommandCategory(group.Key, [.. group]))];

    /// <summary>綁定命令的執行者；已有執行者時取代它。執行者收到的作用對象已經過可用性的檢查，不需要作用對象的命令收到 <see langword="null"/>。</summary>
    public void Bind(string commandId, Action<CommandTarget?> execute)
    {
        ArgumentNullException.ThrowIfNull(execute);
        _executors[Get(commandId).Id] = execute;
    }

    /// <summary>
    /// 組裝完成後的完整性檢查：列出既沒有執行者、也沒有可用性規則的命令。這些命令按下去不會有任何反應，
    /// 清單應該是空的。郵件操作有帳號狀態的可用性規則，在沒有可操作的帳號時一定不可用並說明原因，因此不列入。
    /// </summary>
    public IReadOnlyList<CommandDefinition> FindIncompleteCommands() =>
        [.. All.Where(definition => !definition.IsMailOperation && !_executors.ContainsKey(definition.Id))];

    internal Action<CommandTarget?>? FindExecutor(string commandId) => _executors.GetValueOrDefault(commandId);
}
