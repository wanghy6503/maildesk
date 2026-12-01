using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.ShortcutHelp;

/// <summary>一個命令與它目前生效的所有按鍵。</summary>
public sealed record ShortcutHelpEntry(string Title, IReadOnlyList<string> Shortcuts);

/// <summary>同一個分類中有綁定的命令。</summary>
public sealed record ShortcutHelpGroup(string Category, IReadOnlyList<ShortcutHelpEntry> Entries);

/// <summary>
/// 快捷鍵速查：依分類列出目前生效的綁定，也就是套用範本、自訂與「單鍵快捷鍵」設定之後的結果。沒有綁定的命令與分類不列出。
/// </summary>
public sealed class ShortcutHelpViewModel : OverlayViewModel
{
    private readonly CommandRegistry _registry;
    private readonly ShortcutService _shortcuts;
    private IReadOnlyList<ShortcutHelpGroup> _groups = [];

    public ShortcutHelpViewModel(CommandRegistry registry, ShortcutService shortcuts, IOverlayPresenter presenter)
        : base(presenter)
    {
        _registry = registry;
        _shortcuts = shortcuts;
        Title = StringTable.For<ShortcutHelpStrings>()["Title"];
    }

    public string Title { get; }

    public IReadOnlyList<ShortcutHelpGroup> Groups
    {
        get => _groups;
        private set => SetProperty(ref _groups, value);
    }

    /// <summary>把 <c>app.showShortcuts</c> 綁定到開啟速查。</summary>
    public void BindCommand() => _registry.Bind(CommandIds.ShowShortcuts, _ => Open());

    protected override void Refresh()
    {
        Keymap keymap = _shortcuts.Keymap;
        Groups =
        [
            .. _registry.GroupByCategory()
                .Select(category => new ShortcutHelpGroup(
                    category.Title,
                    [
                        .. category.Commands
                            .Select(definition => new ShortcutHelpEntry(
                                definition.Title,
                                [.. keymap.ShortcutsFor(definition.Id).Select(shortcut => shortcut.ToString())]))
                            .Where(entry => entry.Shortcuts.Count > 0),
                    ]))
                .Where(group => group.Entries.Count > 0),
        ];
    }
}
