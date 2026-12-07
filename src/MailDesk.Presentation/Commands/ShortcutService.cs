using System.Collections.Frozen;

namespace MailDesk.Presentation.Commands;

public enum IgnoredBindingReason
{
    /// <summary>自訂綁定指向登錄表中不存在的命令。</summary>
    UnknownCommand,

    /// <summary>按鍵的文字無法辨識。</summary>
    InvalidShortcut,
}

/// <summary>載入設定時被忽略的自訂綁定，由呼叫端記錄在日誌。</summary>
public sealed record IgnoredCustomBinding(string CommandId, string? Shortcut, IgnoredBindingReason Reason);

/// <summary>
/// 管理快捷鍵設定與目前生效的綁定。每次變更都先檢查衝突：會產生錯誤等級衝突的變更不保存，
/// 回傳造成錯誤的衝突；沒有錯誤時保存並立即生效。
/// </summary>
public sealed class ShortcutService
{
    // 「單鍵快捷鍵」關閉時仍然生效的按鍵：它們不是在打字，不會因為誤觸而執行命令
    private static readonly FrozenSet<CommandKey> AlwaysEnabledKeys = FrozenSet.Create(
        CommandKey.F1,
        CommandKey.F2,
        CommandKey.F3,
        CommandKey.F4,
        CommandKey.F5,
        CommandKey.F6,
        CommandKey.F7,
        CommandKey.F8,
        CommandKey.F9,
        CommandKey.F10,
        CommandKey.F11,
        CommandKey.F12,
        CommandKey.Up,
        CommandKey.Down,
        CommandKey.Left,
        CommandKey.Right,
        CommandKey.Enter,
        CommandKey.Escape,
        CommandKey.Tab,
        CommandKey.Home,
        CommandKey.End,
        CommandKey.PageUp,
        CommandKey.PageDown,
        CommandKey.Delete,
        CommandKey.Backspace,
        CommandKey.Insert);

    private readonly CommandRegistry _registry;
    private readonly IShortcutSettingsStore _store;

    /// <summary>載入保存的設定。指向不存在之命令或無法辨識的自訂綁定被忽略，列在 <see cref="IgnoredBindings"/>。</summary>
    public ShortcutService(CommandRegistry registry, IShortcutSettingsStore store)
    {
        _registry = registry;
        _store = store;
        Settings = store.Load();
        List<IgnoredCustomBinding> ignored = [];
        Keymap = CreateKeymap(Compose(Settings, ignored), Settings);
        IgnoredBindings = ignored;
    }

    public ShortcutSettings Settings { get; private set; }

    public Keymap Keymap { get; private set; }

    public IReadOnlyList<IgnoredCustomBinding> IgnoredBindings { get; }

    /// <summary>
    /// 單鍵綁定：沒有任何一個按鍵含 Ctrl 或 Alt，而且至少有一個按鍵不是功能鍵、方向鍵這類不會在打字時按到的按鍵。
    /// 「單鍵快捷鍵」關閉時這些綁定一律不生效。
    /// </summary>
    public static bool IsSingleKey(Shortcut shortcut) =>
        shortcut.Chords.All(chord => !chord.HasControlOrAlt) && shortcut.Chords.Any(chord => !AlwaysEnabledKeys.Contains(chord.Key));

    /// <summary>目前所有綁定之間的衝突，包含遮蔽；「單鍵快捷鍵」關閉時被停用的綁定也列入，開啟時才不會出現新的錯誤。</summary>
    public IReadOnlyList<ShortcutConflict> FindConflicts() => ShortcutConflicts.Find(Compose(Settings, null));

    public IReadOnlyList<ShortcutConflict> SetTemplate(ShortcutTemplate template) => TryApply(Settings with { Template = template });

    public void SetSingleKeyShortcuts(bool enabled) => Apply(Settings with { SingleKeyShortcuts = enabled });

    /// <summary>以自訂的按鍵清單取代命令在範本中的所有綁定；空的清單表示移除這個命令的所有綁定。</summary>
    public IReadOnlyList<ShortcutConflict> SetCustomBindings(string commandId, IReadOnlyList<Shortcut> shortcuts)
    {
        Dictionary<string, IReadOnlyList<string>> custom = new(Settings.CustomBindings, StringComparer.Ordinal)
        {
            [_registry.Get(commandId).Id] = [.. shortcuts.Select(shortcut => shortcut.ToString())],
        };
        return TryApply(Settings with { CustomBindings = custom });
    }

    /// <summary>還原為範本的預設綁定。範本的綁定可能與其他命令的自訂綁定衝突，因此同樣要通過衝突檢查。</summary>
    public IReadOnlyList<ShortcutConflict> RestoreDefault(string commandId)
    {
        Dictionary<string, IReadOnlyList<string>> custom = new(Settings.CustomBindings, StringComparer.Ordinal);
        custom.Remove(commandId);
        return TryApply(Settings with { CustomBindings = custom });
    }

    /// <summary>移除所有自訂綁定，每個命令都回到範本的預設；範本本身沒有錯誤等級的衝突，所以一定成功。</summary>
    public void RestoreAllDefaults() =>
        Apply(Settings with { CustomBindings = System.Collections.Immutable.ImmutableDictionary<string, IReadOnlyList<string>>.Empty });

    private List<ShortcutConflict> TryApply(ShortcutSettings next)
    {
        List<ShortcutConflict> errors = [.. ShortcutConflicts.Find(Compose(next, null)).Where(conflict => conflict.IsError)];
        if (errors.Count == 0)
        {
            Apply(next);
        }

        return errors;
    }

    private void Apply(ShortcutSettings next)
    {
        _store.Save(next);
        Settings = next;
        Keymap = CreateKeymap(Compose(next, null), next);
    }

    private static Keymap CreateKeymap(IReadOnlyList<ScopedShortcut> bindings, ShortcutSettings settings) =>
        new(settings.SingleKeyShortcutsEnabled ? bindings : bindings.Where(binding => !IsSingleKey(binding.Shortcut)));

    /// <summary>範本加上自訂之後的所有綁定，依登錄表的命令順序；尚未套用「單鍵快捷鍵」設定。</summary>
    private List<ScopedShortcut> Compose(ShortcutSettings settings, List<IgnoredCustomBinding>? ignored)
    {
        Dictionary<string, List<Shortcut>> custom = new(StringComparer.Ordinal);
        foreach ((string commandId, IReadOnlyList<string> texts) in settings.CustomBindings)
        {
            if (!_registry.Contains(commandId))
            {
                ignored?.Add(new IgnoredCustomBinding(commandId, null, IgnoredBindingReason.UnknownCommand));
                continue;
            }

            List<Shortcut> shortcuts = [];
            foreach (string text in texts)
            {
                if (Shortcut.TryParse(text, out Shortcut shortcut))
                {
                    shortcuts.Add(shortcut);
                }
                else
                {
                    ignored?.Add(new IgnoredCustomBinding(commandId, text, IgnoredBindingReason.InvalidShortcut));
                }
            }

            custom[commandId] = shortcuts;
        }

        ILookup<string, Shortcut> template = ShortcutTemplates.Bindings(settings.Template)
            .ToLookup(binding => binding.CommandId, binding => binding.Shortcut, StringComparer.Ordinal);
        return
        [
            .. _registry.All.SelectMany(definition =>
                (custom.TryGetValue(definition.Id, out List<Shortcut>? shortcuts) ? shortcuts : template[definition.Id])
                    .Distinct()
                    .Select(shortcut => new ScopedShortcut(definition.Id, definition.Scope, shortcut))),
        ];
    }
}
