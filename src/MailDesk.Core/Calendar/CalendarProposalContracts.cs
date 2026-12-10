namespace MailDesk.Core.Calendar;

/// <summary>來賓提議的新時間：開始與結束（形式與事件的欄位相同：全天是日期，計時是確切的時刻），以及一段說明。</summary>
/// <param name="Start">提議的開始。</param>
/// <param name="End">提議的結束（全天是不含的結束日）。</param>
/// <param name="Comment">說明；沒有時是空字串。</param>
public sealed record CalendarProposal(CalendarTime Start, CalendarTime End, string Comment);

/// <summary>提議新時間或拒絕提議的結果。</summary>
public enum CalendarProposalOutcome
{
    /// <summary>已記錄，交給寄送（在待寄匣中）。</summary>
    Queued,

    /// <summary>我不是這個事件的來賓（或拒絕時不是主辦人），不能這樣做。</summary>
    NotAllowed,

    /// <summary>事件、那一次或邀請郵件已不存在，或無法解讀。</summary>
    EventNotFound,

    /// <summary>事件沒有可以寄給的主辦人（或提議的人）。</summary>
    NoRecipient,

    /// <summary>提議的時間不合規則（結束早於開始，或全天與計時混用）。</summary>
    InvalidTime,
}

/// <summary>
/// 來賓的「提議新時間」：以 iTIP 的 <c>COUNTER</c> 寄給主辦人（只有我的與會者、回覆狀態是暫定、新的開始與結束與說明）；
/// 我在行事曆中的副本不變。可以從任何執行緒呼叫。
/// </summary>
public interface ICalendarProposals
{
    /// <summary>
    /// 為我的行事曆中的事件提議新時間。<paramref name="occurrence"/> 是重複事件的那一次（提議只針對那一次），不重複時為 <see langword="null"/>。
    /// </summary>
    Task<CalendarProposalOutcome> ProposeAsync(CalendarResourceId resource, CalendarTime? occurrence, CalendarProposal proposal, CancellationToken cancellationToken = default);
}
