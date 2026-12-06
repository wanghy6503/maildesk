using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Operations;

/// <summary>郵件的選單定義。項目的圖示、快捷鍵與可用性在展開時取自登錄表。</summary>
public static class MailMenus
{
    /// <summary>
    /// 清單的右鍵選單。在選取中的項目上按右鍵不改變選取，不在選取中時只選取該項目，
    /// 所以選單的項目作用在一般的「選取的討論串」作用對象上；呼叫端先依這個規則調整選取，再以調整後的選取產生選單。
    /// </summary>
    /// <param name="read">這一次會送出的已讀動作（<see cref="MailActionKind.MarkRead"/> 或 <see cref="MailActionKind.MarkUnread"/>）；選單只放對應的那一個命令。</param>
    /// <param name="star">這一次會送出的星號動作（<see cref="MailActionKind.Star"/> 或 <see cref="MailActionKind.Unstar"/>）；選單項目的文字依它。</param>
    /// <param name="junkView">目前的檢視是垃圾郵件；選單放「不是垃圾郵件」，否則放「標為垃圾郵件」。</param>
    /// <param name="snoozed">選取中有稍後處理中的討論串；選單在「稍後處理」之後多放「取消稍後處理」。</param>
    /// <param name="reminder">選取中有等待中或已觸發的提醒；選單在「設定提醒」之後多放「取消提醒」。</param>
    /// <param name="reminderDue">選取中有已觸發而未看過的提醒；選單另外放「已看過」。</param>
    /// <remarks>資料夾窗格的右鍵選單屬於資料夾管理。</remarks>
    public static CommandMenu ThreadList(MailActionKind read, MailActionKind star, bool junkView, bool snoozed = false, bool reminder = false, bool reminderDue = false) => new(
    [
        CommandIds.ListOpen,
        CommandIds.ReadingOpenInNewWindow,
        CommandMenu.Separator,
        CommandIds.Reply,
        CommandIds.ReplyAll,
        CommandIds.Forward,
        CommandMenu.Separator,
        CommandIds.Archive,
        CommandIds.Delete,
        junkView ? CommandIds.MarkNotJunk : CommandIds.MarkJunk,
        CommandIds.Move,
        CommandIds.Label,
        CommandMenu.Separator,
        read == MailActionKind.MarkRead ? CommandIds.MarkRead : CommandIds.MarkUnread,
        CommandIds.ToggleStar,
        CommandMenu.Separator,
        CommandIds.Snooze,
        .. snoozed ? [CommandIds.Unsnooze] : Array.Empty<string>(),
        CommandIds.SetReminder,
        .. reminder ? [CommandIds.CancelReminder] : Array.Empty<string>(),
        .. reminderDue ? [CommandIds.MarkReminderSeen] : Array.Empty<string>(),
        CommandMenu.Separator,
        CommandIds.RemoveFromView,
    ])
    {
        Titles = new Dictionary<string, string> { [CommandIds.ToggleStar] = MailOperationText.ActionName(star) },
    };

    /// <summary>閱讀區郵件卡片的逐封命令：作用在有焦點的郵件，沒有時是討論串最後一封顯示的郵件。</summary>
    public static CommandMenu Message { get; } = new(
    [
        CommandIds.MessageMarkUnread,
        CommandIds.MessageToggleStar,
        CommandIds.MessageDelete,
    ]);

    /// <summary>
    /// 批次面板的命令：選取兩個以上時可以對整個選取執行的郵件操作。不可用的命令仍然列出，
    /// 跨帳號時移動與標籤因此能說明要先選取同一個帳號的郵件。
    /// </summary>
    public static IReadOnlyList<string> Batch { get; } =
    [
        CommandIds.Archive,
        CommandIds.Delete,
        CommandIds.MarkJunk,
        CommandIds.Move,
        CommandIds.Label,
        CommandIds.MarkRead,
        CommandIds.MarkUnread,
        CommandIds.ToggleStar,
        CommandIds.RemoveFromView,
    ];
}
