using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Calendar;

/// <summary>一封由 MailDesk 寄出的邀請郵件的識別。</summary>
public readonly record struct CalendarInvitationId(long Value);

/// <summary>邀請郵件的種類（iTIP 的方法）。</summary>
public enum CalendarInvitationKind
{
    /// <summary>邀請或更新。</summary>
    Request,

    /// <summary>取消。</summary>
    Cancel,

    /// <summary>提議新時間。</summary>
    Counter,

    /// <summary>拒絕提議的時間。</summary>
    DeclineCounter,
}

/// <summary>邀請郵件沒有寄出的原因。</summary>
public enum CalendarInvitationProblemReason
{
    /// <summary>沒有可以寄送的身分（身分被刪除或帳號已停用）。</summary>
    IdentityUnavailable,

    /// <summary>其他原因無法交給寄送（例如內容無法寫入）。</summary>
    Failed,
}

/// <summary>一封沒有寄出、需要使用者處理的邀請郵件。</summary>
/// <param name="Invitation">邀請郵件。</param>
/// <param name="Account">寄件的帳號。</param>
/// <param name="Kind">種類。</param>
/// <param name="Subject">郵件的主旨（含事件的標題）。</param>
/// <param name="Reason">原因。</param>
/// <param name="OccurredAt">要寄的時間（寫入確認或提議的時刻）。</param>
public sealed record CalendarInvitationProblem(
    CalendarInvitationId Invitation,
    AccountId Account,
    CalendarInvitationKind Kind,
    string Subject,
    CalendarInvitationProblemReason Reason,
    DateTimeOffset OccurredAt);

/// <summary>
/// MailDesk 代替使用者寄出的邀請郵件（伺服器不代寄時的邀請、更新與取消，以及提議新時間與拒絕提議）。
/// 每一封恰好交給寄送一次；沒有寄出的列入需要處理，可以再試一次或放棄。可以從任何執行緒呼叫。
/// </summary>
public interface ICalendarInvitations
{
    /// <summary>需要處理的邀請郵件改變時引發；可能在任何執行緒上引發。</summary>
    event EventHandler? Changed;

    /// <summary>沒有寄出、需要使用者處理的邀請郵件，依要寄的時間。</summary>
    Task<IReadOnlyList<CalendarInvitationProblem>> GetProblemsAsync(CancellationToken cancellationToken = default);

    /// <summary>再試一次：重新交給寄送（例如補上寄件身分之後）。不是需要處理的項目時不做任何事。</summary>
    Task RetryAsync(CalendarInvitationId invitation, CancellationToken cancellationToken = default);

    /// <summary>放棄：不寄這封邀請郵件。不是需要處理的項目時不做任何事。</summary>
    Task DiscardAsync(CalendarInvitationId invitation, CancellationToken cancellationToken = default);
}
