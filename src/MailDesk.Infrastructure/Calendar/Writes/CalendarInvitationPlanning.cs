using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.Storage;

namespace MailDesk.Infrastructure.Calendar.Writes;

/// <summary>要寄的邀請的 iTIP 方法。</summary>
public enum CalendarInvitationMethod
{
    /// <summary>邀請或更新（<c>REQUEST</c>）。</summary>
    Request,

    /// <summary>取消（<c>CANCEL</c>）。</summary>
    Cancel,

    /// <summary>提議新時間（<c>COUNTER</c>）。</summary>
    Counter,

    /// <summary>拒絕提議（<c>DECLINECOUNTER</c>）。</summary>
    DeclineCounter,
}

/// <summary>
/// 一次確認的寫入：決定要寄的邀請需要的內容。分割確認兩次：先是剩下的部分建立（<see cref="Before"/> 為 <see langword="null"/>、
/// <see cref="Uid"/> 是剩下的部分的新 <c>UID</c>），再是原系列截止。
/// </summary>
/// <param name="Account">行事曆的帳號（寄件的帳號）。</param>
/// <param name="Calendar">行事曆。</param>
/// <param name="Capabilities">行事曆的能力描述（伺服器是否代寄邀請）。</param>
/// <param name="MyAddresses">我的位址：帳號的身分與行事曆使用者位址（判斷我是不是主辦人、收件者不含我自己）。</param>
/// <param name="Kind">寫入的種類：建立、修改、刪除、分割或復原。</param>
/// <param name="Before">寫入之前伺服器上的原文；新資源（建立、重新建立、分割的剩下的部分）為 <see langword="null"/>。</param>
/// <param name="After">寫入之後的原文；刪除資源時為 <see langword="null"/>。</param>
/// <param name="ChangedFields">實際寫入的欄位（引擎的結果）。</param>
/// <param name="Scope">範圍；建立與復原為 <see langword="null"/>。</param>
/// <param name="Occurrence">目標：重複事件的那一次；不重複、建立與復原為 <see langword="null"/>。</param>
/// <param name="Uid">寫入的事件的 <c>UID</c>；復原時是資源中第一個事件的。</param>
public sealed record CalendarInvitationInput(
    AccountId Account,
    CalendarId Calendar,
    CalendarCapabilities Capabilities,
    IReadOnlyList<string> MyAddresses,
    CalendarWriteKind Kind,
    string? Before,
    string? After,
    IReadOnlyList<CalendarFieldKind> ChangedFields,
    CalendarEditScope? Scope,
    CalendarTime? Occurrence,
    string Uid);

/// <summary>一封要寄的邀請：記錄在 <c>calendar_invitation</c>，由寄送服務建立草稿、凍結並交給寄送。</summary>
/// <param name="Method">方法。</param>
/// <param name="Recipients">收件者的位址（不含我自己）；至少一個。</param>
/// <param name="CalendarText">要附上的行事曆檔（帶 <c>METHOD</c>、不含提醒）。</param>
/// <param name="Subject">郵件的主旨。</param>
/// <param name="Summary">郵件內文的純文字摘要（時間、地點與描述）。</param>
public sealed record CalendarInvitationPlan(CalendarInvitationMethod Method, IReadOnlyList<string> Recipients, string CalendarText, string Subject, string Summary);

/// <summary>
/// 決定一次寫入要寄的邀請。在確認寫入的那個寫入交易中被呼叫（結果與確認一起寫入，所以每次寫入的邀請恰好記錄一次），
/// 所以必須是快速、沒有輸入輸出的純函式：不讀取資料庫、不等待、不擲出例外（無法決定時傳回空的清單）。
/// 早已套用的確認（同一筆寫入已經在伺服器上）不呼叫它。
/// </summary>
public interface ICalendarInvitationPlanner
{
    /// <summary>要記錄的邀請；不需要寄時是空的（例如伺服器代寄、我不是主辦人、沒有其他與會者、只改提醒或顯示為）。</summary>
    IReadOnlyList<CalendarInvitationPlan> Plan(CalendarInvitationInput input);
}

/// <summary>預設的規劃者：不記錄任何邀請（還沒有由用戶端寄出邀請的實作時）。</summary>
public sealed class NoCalendarInvitations : ICalendarInvitationPlanner
{
    public IReadOnlyList<CalendarInvitationPlan> Plan(CalendarInvitationInput input) => [];
}
