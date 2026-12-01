namespace MailDesk.Presentation.Commands;

/// <summary>一個綁定：命令、它的作用域與按鍵。</summary>
public sealed record ScopedShortcut(string CommandId, CommandScope Scope, Shortcut Shortcut);

/// <summary>
/// 目前生效的綁定：套用範本、自訂與「單鍵快捷鍵」設定之後的結果。按鍵的解析、選單與命令面板的快捷鍵文字、
/// 快捷鍵速查都讀取同一份資料。
/// </summary>
public sealed class Keymap
{
    private readonly Dictionary<(CommandScope Scope, Shortcut Shortcut), string> _commands = [];
    private readonly HashSet<(CommandScope Scope, KeyChord First)> _sequenceStarts = [];
    private readonly Dictionary<string, List<Shortcut>> _shortcutsByCommand = new(StringComparer.Ordinal);

    public Keymap(IEnumerable<ScopedShortcut> bindings)
    {
        Bindings = [.. bindings];
        foreach (ScopedShortcut binding in Bindings)
        {
            // 同一個作用域內的重複綁定是錯誤，不會被保存；萬一出現，登錄順序在前的命令優先
            _commands.TryAdd((binding.Scope, binding.Shortcut), binding.CommandId);
            if (binding.Shortcut.IsSequence)
            {
                _sequenceStarts.Add((binding.Scope, binding.Shortcut.First));
            }

            if (!_shortcutsByCommand.TryGetValue(binding.CommandId, out List<Shortcut>? shortcuts))
            {
                _shortcutsByCommand[binding.CommandId] = shortcuts = [];
            }

            shortcuts.Add(binding.Shortcut);
        }
    }

    public IReadOnlyList<ScopedShortcut> Bindings { get; }

    /// <summary>命令目前生效的按鍵，依範本與自訂中的順序。</summary>
    public IReadOnlyList<Shortcut> ShortcutsFor(string commandId) =>
        _shortcutsByCommand.TryGetValue(commandId, out List<Shortcut>? shortcuts) ? shortcuts : [];

    /// <summary>選單與命令面板顯示的快捷鍵文字：第一個生效的按鍵；沒有綁定時是空字串。</summary>
    public string ShortcutText(string commandId) =>
        ShortcutsFor(commandId) is [var first, ..] ? first.ToString() : string.Empty;

    internal string? FindCommand(CommandScope scope, Shortcut shortcut) => _commands.GetValueOrDefault((scope, shortcut));

    internal bool StartsSequence(CommandScope scope, KeyChord first) => _sequenceStarts.Contains((scope, first));
}
