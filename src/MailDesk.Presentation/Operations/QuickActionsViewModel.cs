using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Operations;

/// <summary>清單列上的一個快速動作按鈕。</summary>
/// <param name="Action">動作。</param>
/// <param name="CommandId">對應的命令，也是按鈕的自動化識別碼。</param>
/// <param name="Label">按鈕的文字與輔助名稱；切換類的動作說的是這一次會做什麼。</param>
/// <param name="Icon">圖示名稱；沒有圖示時為 <see langword="null"/>。</param>
/// <param name="UnavailableReason">不可用的原因；可用時為 <see langword="null"/>。</param>
public sealed record QuickActionItem(QuickAction Action, string CommandId, string Label, string? Icon, string? UnavailableReason)
{
    public bool IsAvailable => UnavailableReason is null;
}

/// <summary>
/// 滑過快速動作：清單列在滑鼠停留時與鍵盤的前導項目上顯示最多四個按鈕，作用在該列而不是選取。
/// </summary>
/// <remarks>
/// 按鈕的可用性與對應的命令完全相同（同一個命令系統，只是換成以該列為作用對象），
/// 不可用時仍然顯示並能取得原因。寬與窄兩種列版型顯示同一組按鈕。
/// </remarks>
public sealed class QuickActionsViewModel
{
    private readonly ISettingsStore _settings;
    private readonly CommandDispatcher _commands;
    private readonly MailCommandBindings _bindings;
    private readonly StringTable _text = StringTable.For<CommandStrings>();
    private QuickActionPreferences _preferences;

    /// <param name="settings">設定的讀寫；使用者的選擇與順序保存在其中。</param>
    /// <param name="commands">命令系統；按鈕的可用性來自它。</param>
    /// <param name="bindings">執行動作的一方；切換類的動作依該列目前的狀態送出明確的值。</param>
    public QuickActionsViewModel(
        ISettingsStore settings,
        CommandDispatcher commands,
        MailCommandBindings bindings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(bindings);
        _settings = settings;
        _commands = commands;
        _bindings = bindings;
        _preferences = settings.Read(QuickActionPreferences.SectionName, QuickActionPreferences.Default);
    }

    /// <summary>使用者的選擇或順序改變之後引發；清單列要重新取得按鈕。</summary>
    public event EventHandler? Changed;

    /// <summary>使用者可以選擇與排列的動作，依固定的順序顯示在設定中。</summary>
    public static IReadOnlyList<QuickAction> Choices { get; } = Enum.GetValues<QuickAction>();

    /// <summary>動作在設定中顯示的名稱。</summary>
    public static string ChoiceName(QuickAction action) => StringTable.For<MailOperationStrings>()["QuickAction." + action];

    /// <summary>設定中「這個位置不放按鈕」的名稱。</summary>
    public static string NoChoiceName => StringTable.For<MailOperationStrings>()["QuickActions.None"];

    /// <summary>設定中第 <paramref name="slot"/> 個位置（從 1 開始）的輔助名稱。</summary>
    public static string SlotName(int slot) => StringTable.For<MailOperationStrings>().Format("QuickActions.Slot", slot);

    /// <summary>目前顯示的動作，依顯示順序；最多四個。</summary>
    public IReadOnlyList<QuickAction> Chosen => _preferences.Resolve();

    /// <summary>改變使用者的選擇與順序並立即保存；重複的動作只留第一個，超過上限的不顯示。</summary>
    public void Choose(IReadOnlyList<QuickAction> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        _preferences = _preferences with { Actions = [.. actions] };
        _settings.Write(QuickActionPreferences.SectionName, _preferences);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>一列要顯示的按鈕，依顯示順序。</summary>
    public IReadOnlyList<QuickActionItem> For(ThreadId thread) => [.. Chosen.Select(action => Build(thread, action))];

    /// <summary>執行一列的快速動作；不可用時不執行。</summary>
    public void Invoke(ThreadId thread, QuickAction action)
    {
        if (Build(thread, action) is not { IsAvailable: true })
        {
            return;
        }

        if (action == QuickAction.Move)
        {
            _bindings.OpenMovePicker?.Invoke([thread]);
            return;
        }

        if (action == QuickAction.Snooze)
        {
            _bindings.OpenSnoozePicker?.Invoke([thread]);
            return;
        }

        _bindings.Run(new MailAction(KindOf(thread, action)), [thread]);
    }

    /// <summary>快速動作對應的命令；可用性與執行都以它為準。</summary>
    public string CommandOf(ThreadId thread, QuickAction action) => action switch
    {
        QuickAction.Archive => CommandIds.Archive,
        QuickAction.Delete => CommandIds.Delete,
        QuickAction.MarkJunk => CommandIds.MarkJunk,
        QuickAction.ToggleRead => _bindings.ReadKind(thread) == MailActionKind.MarkRead ? CommandIds.MarkRead : CommandIds.MarkUnread,
        QuickAction.ToggleStar => CommandIds.ToggleStar,
        QuickAction.RemoveFromView => CommandIds.RemoveFromView,
        QuickAction.Snooze => CommandIds.Snooze,
        _ => CommandIds.Move,
    };

    private MailActionKind KindOf(ThreadId thread, QuickAction action) => action switch
    {
        QuickAction.Archive => MailActionKind.Archive,
        QuickAction.Delete => MailActionKind.Delete,
        QuickAction.MarkJunk => MailActionKind.MarkJunk,
        QuickAction.ToggleRead => _bindings.ReadKind(thread),
        QuickAction.ToggleStar => _bindings.StarKind([thread]),
        _ => MailActionKind.RemoveFromView,
    };

    private QuickActionItem Build(ThreadId thread, QuickAction action)
    {
        string commandId = CommandOf(thread, action);
        CommandDefinition definition = _commands.Registry.Get(commandId);
        CommandAvailability availability = _commands.GetAvailability(
            commandId,
            new CommandTarget(CommandTargetKind.SelectedConversations, [thread]));
        return new QuickActionItem(action, commandId, Label(thread, action, definition), definition.Icon, availability.Reason);
    }

    /// <summary>
    /// 星號沒有獨立的命令，所以按鈕說的是這一次會做什麼；其餘的動作用命令自己的標題。
    /// </summary>
    private string Label(ThreadId thread, QuickAction action, CommandDefinition definition) =>
        action == QuickAction.ToggleStar
            ? MailOperationText.ActionName(_bindings.StarKind([thread]))
            : _text[definition.Id];
}
