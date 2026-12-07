using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Reading;

/// <summary>
/// 卡片上逐封命令的執行者，由外殼以命令系統實作：可用性與不可用的原因和快捷鍵、選單完全相同，
/// 作用對象是那張卡片的郵件。閱讀區沒有它時（例如獨立閱讀視窗），一般郵件的卡片不顯示這些按鈕。
/// </summary>
public interface IReadingMessageCommands
{
    /// <summary>
    /// 命令作用在這封郵件上時不可用的原因（已在地化）；可用時為 <see langword="null"/>。
    /// 命令還沒有登錄（功能尚未提供）時也傳回原因，按鈕因此顯示為停用。
    /// </summary>
    string? FindUnavailableReason(string commandId, ThreadId thread, MessageId message);

    /// <summary>以這封郵件為作用對象執行命令；不可用時說明原因而不執行。</summary>
    void Execute(string commandId, ThreadId thread, MessageId message);

    /// <summary>以這封郵件為作用對象開啟逐封命令的選單（<see cref="ReadingMessageCommandIds.Menu"/>）。</summary>
    void ShowMenu(ThreadId thread, MessageId message);
}

/// <summary>卡片按鈕與「更多」選單對應的命令識別字。</summary>
public static class ReadingMessageCommandIds
{
    public const string Reply = CommandIds.MessageReply;
    public const string ReplyAll = CommandIds.MessageReplyAll;
    public const string Forward = CommandIds.MessageForward;
    public const string ForwardAsAttachment = CommandIds.ForwardAsAttachment;
    public const string Resend = CommandIds.MessageResend;

    /// <summary>
    /// 「更多」選單的項目，依序排列：將這封標為未讀、加上或移除這封的星號、刪除這封、以附件轉寄、再次寄送、
    /// 列印這封郵件、檢視原始郵件、匯出為 EML、上傳到帳號。沒有登錄的命令由呼叫端略過；再次寄送是否可用（由我的身分寄出時）、
    /// 上傳是否可用（本機封存中的郵件）由命令自己的可用性決定。
    /// </summary>
    public static IReadOnlyList<string> Menu { get; } =
    [
        CommandIds.MessageMarkUnread,
        CommandIds.MessageToggleStar,
        CommandIds.MessageDelete,
        ForwardAsAttachment,
        Resend,
        CommandIds.ReadingPrintMessage,
        CommandIds.MessageViewSource,
        CommandIds.MessageExportEml,
        CommandIds.UploadToAccount,
    ];
}
