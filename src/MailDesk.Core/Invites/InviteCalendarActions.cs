using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Invites;

/// <summary>
/// 邀請卡片上與行事曆有關的動作：來賓對邀請提議新時間、主辦人接受或拒絕收到的提議、來賓把被取消的事件從行事曆移除。
/// 帳號沒有開啟行事曆同步、或卡片不提供那個動作時不做任何事。可以從任何執行緒呼叫。
/// </summary>
public interface IInviteCalendarActions
{
    /// <summary>
    /// 對郵件中的邀請提議新時間（我是與會者）：<c>COUNTER</c> 寄給主辦人；邀請只針對某一次時提議也只針對那一次。
    /// </summary>
    Task<CalendarProposalOutcome> ProposeAsync(MessageId message, CalendarProposal proposal, CancellationToken cancellationToken = default);

    /// <summary>
    /// 接受郵件中的提議（我是主辦人、行事曆中有那個事件）：以一般的編輯把事件改到提議的時間（提議帶 <c>RECURRENCE-ID</c> 時只有那一次，
    /// 否則所有的發生），之後的更新由那次寫入寄出。
    /// </summary>
    /// <returns>編輯的結果；郵件不是可以接受的提議時為 <see langword="null"/>。</returns>
    Task<CalendarEventEditResult?> AcceptProposalAsync(MessageId message, CancellationToken cancellationToken = default);

    /// <summary>拒絕郵件中的提議（我是主辦人）：<c>DECLINECOUNTER</c> 寄給提議的人。</summary>
    Task<CalendarProposalOutcome> DeclineProposalAsync(MessageId message, CancellationToken cancellationToken = default);

    /// <summary>
    /// 把郵件中被取消的事件從我的行事曆移除（我的副本）：整個事件時刪除副本，只取消某一次時只移除那一次（不改序號）。
    /// </summary>
    /// <returns>編輯的結果；郵件不是取消、沒有我的副本或沒有移除的服務時為 <see langword="null"/>。</returns>
    Task<CalendarEventEditResult?> RemoveCancelledAsync(MessageId message, CancellationToken cancellationToken = default);
}
