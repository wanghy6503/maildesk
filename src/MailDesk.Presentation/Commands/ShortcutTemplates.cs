using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace MailDesk.Presentation.Commands;

/// <summary>預設綁定的範本。Gmail 風格包含 Outlook 風格的所有綁定，再加上單鍵的綁定。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ShortcutTemplate>))]
public enum ShortcutTemplate
{
    Outlook,
    Gmail,
}

/// <summary>命令與綁定它的按鍵。</summary>
public readonly record struct CommandShortcut(string CommandId, Shortcut Shortcut);

public static class ShortcutTemplates
{
    private static readonly ImmutableArray<CommandShortcut> Outlook =
    [
        Bind(CommandIds.CommandPalette, "Ctrl+Shift+P"),
        Bind(CommandIds.ShowShortcuts, "Ctrl+/"),

        // 閱讀區擁有焦點時 Ctrl+, 是上一個討論串（內層作用域遮蔽外層），其他區域開啟設定中心
        Bind(CommandIds.Settings, "Ctrl+,"),
        Bind(CommandIds.ToggleFolderPane, "Alt+F1"),
        Bind(CommandIds.FocusSearch, "Ctrl+E"),
        Bind(CommandIds.FocusNextRegion, "F6"),
        Bind(CommandIds.FocusPreviousRegion, "Shift+F6"),
        Bind(CommandIds.FocusNavigation, "Alt+1"),
        Bind(CommandIds.FocusList, "Alt+2"),
        Bind(CommandIds.FocusReading, "Alt+3"),
        Bind(CommandIds.Escape, "Esc"),
        Bind(CommandIds.Back, "Alt+Left"),
        Bind(CommandIds.GoToInbox, "Ctrl+Shift+I"),
        Bind(CommandIds.ListSelectNext, "Down"),
        Bind(CommandIds.ListSelectPrevious, "Up"),
        Bind(CommandIds.ListExtendNext, "Shift+Down"),
        Bind(CommandIds.ListExtendPrevious, "Shift+Up"),
        Bind(CommandIds.ListMoveLeadNext, "Ctrl+Down"),
        Bind(CommandIds.ListMoveLeadPrevious, "Ctrl+Up"),
        Bind(CommandIds.ListToggleLead, "Ctrl+Space"),
        Bind(CommandIds.ListSelectFirst, "Home"),
        Bind(CommandIds.ListSelectLast, "End"),
        Bind(CommandIds.ListPageUp, "PageUp"),
        Bind(CommandIds.ListPageDown, "PageDown"),
        Bind(CommandIds.ListExtendToFirst, "Shift+Home"),
        Bind(CommandIds.ListExtendToLast, "Shift+End"),
        Bind(CommandIds.ListSelectAll, "Ctrl+A"),
        Bind(CommandIds.ListOpen, "Enter"),
        Bind(CommandIds.ReadingNextConversation, "Ctrl+."),
        Bind(CommandIds.ReadingPreviousConversation, "Ctrl+,"),
        Bind(CommandIds.ReadingFind, "Ctrl+F"),
        Bind(CommandIds.ReadingPrint, "Ctrl+P"),
        Bind(CommandIds.Compose, "Ctrl+N"),
        Bind(CommandIds.Sync, "F5"),
        Bind(CommandIds.Reply, "Ctrl+R"),
        Bind(CommandIds.ReplyAll, "Ctrl+Shift+R"),
        Bind(CommandIds.Forward, "Ctrl+Shift+F"),
        Bind(CommandIds.Archive, "Backspace"),
        Bind(CommandIds.Delete, "Delete"),
        Bind(CommandIds.MarkRead, "Ctrl+Q"),
        Bind(CommandIds.MarkUnread, "Ctrl+U"),
        Bind(CommandIds.ToggleStar, "Insert"),
        Bind(CommandIds.Move, "Ctrl+Shift+V"),
        Bind(CommandIds.DeletePermanently, "Shift+Delete"),
        Bind(CommandIds.Undo, "Ctrl+Z"),
        Bind(CommandIds.GoToCalendar, "Ctrl+2"),

        // 行事曆作用域：上一段與下一段、切換四種檢視（方向鍵與 Enter 留給行事曆的檢視本身，在事件之間移動與開啟詳情）
        Bind(CommandIds.CalendarPrevious, "Ctrl+Alt+Left"),
        Bind(CommandIds.CalendarNext, "Ctrl+Alt+Right"),
        Bind(CommandIds.CalendarViewDay, "Ctrl+Alt+1"),
        Bind(CommandIds.CalendarViewWeek, "Ctrl+Alt+2"),
        Bind(CommandIds.CalendarViewMonth, "Ctrl+Alt+3"),
        Bind(CommandIds.CalendarViewAgenda, "Ctrl+Alt+4"),

        // 行事曆的編輯：重做與新增事件在整個行事曆中解析（Ctrl+N 在行事曆中遮蔽新增郵件）；
        // 作用在選取的事件的按鍵只在中間的事件中解析（Delete 遮蔽刪除郵件，Alt+Left 遮蔽返回，行事曆中沒有可以返回的檢視）
        Bind(CommandIds.Redo, "Ctrl+Y"),
        Bind(CommandIds.Redo, "Ctrl+Shift+Z"),
        Bind(CommandIds.CalendarNewEvent, "Ctrl+N"),
        Bind(CommandIds.CalendarEditEvent, "F2"),
        Bind(CommandIds.CalendarDeleteEvent, "Delete"),
        Bind(CommandIds.CalendarMoveEarlier, "Alt+Up"),
        Bind(CommandIds.CalendarMoveLater, "Alt+Down"),
        Bind(CommandIds.CalendarMovePreviousDay, "Alt+Left"),
        Bind(CommandIds.CalendarMoveNextDay, "Alt+Right"),
        Bind(CommandIds.CalendarEndEarlier, "Alt+Shift+Up"),
        Bind(CommandIds.CalendarEndLater, "Alt+Shift+Down"),

        // 導覽作用域：Delete 在資料夾窗格中刪除資料夾，遮蔽視窗作用域的刪除郵件（導覽擁有焦點時它本來就沒有作用對象）
        Bind(CommandIds.FolderCreate, "Ctrl+Shift+E"),
        Bind(CommandIds.FolderRename, "F2"),
        Bind(CommandIds.FolderDelete, "Delete"),

        // 撰寫作用域：撰寫檢視擁有焦點時遮蔽外層的綁定（Ctrl+U 是底線而不是標為未讀）
        Bind(CommandIds.ComposeSend, "Ctrl+Enter"),
        Bind(CommandIds.ComposeSend, "Alt+S"),
        Bind(CommandIds.ComposeDiscard, "Ctrl+Shift+D"),
        Bind(CommandIds.ComposeAttach, "Ctrl+Shift+A"),
        Bind(CommandIds.ComposeFocusTo, "Ctrl+Shift+T"),
        Bind(CommandIds.ComposeShowCc, "Ctrl+Shift+C"),
        Bind(CommandIds.ComposeShowBcc, "Ctrl+Shift+B"),
        Bind(CommandIds.FormatBold, "Ctrl+B"),
        Bind(CommandIds.FormatItalic, "Ctrl+I"),
        Bind(CommandIds.FormatUnderline, "Ctrl+U"),
        Bind(CommandIds.FormatBulletList, "Ctrl+Shift+8"),
        Bind(CommandIds.FormatOrderedList, "Ctrl+Shift+7"),
        Bind(CommandIds.FormatQuote, "Ctrl+Shift+9"),
        Bind(CommandIds.FormatIndent, "Ctrl+]"),
        Bind(CommandIds.FormatOutdent, "Ctrl+["),
        Bind(CommandIds.FormatLink, "Ctrl+K"),
        Bind(CommandIds.FormatClear, "Ctrl+\\"),
    ];

    private static readonly ImmutableArray<CommandShortcut> GmailAdditions =
    [
        Bind(CommandIds.ShowShortcuts, "Shift+/"),
        Bind(CommandIds.FocusSearch, "/"),
        Bind(CommandIds.GoToInbox, "G I"),
        Bind(CommandIds.GoToStarred, "G S"),
        Bind(CommandIds.GoToDrafts, "G D"),
        Bind(CommandIds.GoToSent, "G T"),
        Bind(CommandIds.ListSelectNext, "J"),
        Bind(CommandIds.ListSelectPrevious, "K"),
        Bind(CommandIds.ListToggleLead, "X"),
        Bind(CommandIds.ListOpen, "O"),
        Bind(CommandIds.ReadingNextConversation, "J"),
        Bind(CommandIds.ReadingPreviousConversation, "K"),
        Bind(CommandIds.Compose, "C"),
        Bind(CommandIds.Reply, "R"),
        Bind(CommandIds.ReplyAll, "A"),
        Bind(CommandIds.Forward, "F"),
        Bind(CommandIds.Archive, "E"),
        Bind(CommandIds.Delete, "Shift+3"),
        Bind(CommandIds.MarkRead, "Shift+I"),
        Bind(CommandIds.MarkUnread, "Shift+U"),
        Bind(CommandIds.ToggleStar, "S"),
        Bind(CommandIds.Move, "V"),
        Bind(CommandIds.RemoveFromView, "Y"),
        Bind(CommandIds.MarkJunk, "Shift+1"),
        Bind(CommandIds.Label, "L"),
        Bind(CommandIds.Undo, "Z"),
        Bind(CommandIds.CalendarToday, "T"),
        Bind(CommandIds.CalendarViewDay, "1"),
        Bind(CommandIds.CalendarViewWeek, "2"),
        Bind(CommandIds.CalendarViewMonth, "3"),
        Bind(CommandIds.CalendarViewAgenda, "4"),
        Bind(CommandIds.CalendarNewEvent, "C"),
    ];

    private static readonly ImmutableArray<CommandShortcut> Gmail = [.. Outlook, .. GmailAdditions];

    /// <summary>範本的所有綁定；同一個命令的綁定依 Outlook 風格在前、Gmail 風格另加的在後。</summary>
    public static IReadOnlyList<CommandShortcut> Bindings(ShortcutTemplate template) => template == ShortcutTemplate.Gmail ? Gmail : Outlook;

    /// <summary>「單鍵快捷鍵」沒有明確設定時的值：Outlook 風格預設關閉，Gmail 風格預設開啟。</summary>
    public static bool SingleKeyShortcutsByDefault(ShortcutTemplate template) => template == ShortcutTemplate.Gmail;

    private static CommandShortcut Bind(string commandId, string shortcut) => new(commandId, Shortcut.Parse(shortcut));
}
