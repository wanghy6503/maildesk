namespace MailDesk.Core.Calendar;

/// <summary>
/// 收到主辦人取消的邀請時，從我的行事曆移除我的副本：整個事件時刪除我的副本，某一次時只移除那一次。
/// 這是來賓對自己副本的修改：不改序號與時間戳記，不寄任何邀請；與其他編輯相同經過意圖、投影與送出，也進入復原堆疊。
/// </summary>
public interface ICalendarCancellations
{
    /// <summary>
    /// 移除被取消的事件。<paramref name="occurrence"/> 是被取消的那一次（邀請的 <c>RECURRENCE-ID</c>）；
    /// 為 <see langword="null"/> 時移除整個事件（刪除我的副本）。結果與其他編輯相同：排入、沒有改變（那一次已不在）、事件不存在等。
    /// </summary>
    Task<CalendarEventEditResult> RemoveCancelledAsync(CalendarResourceId resource, CalendarTime? occurrence, CancellationToken cancellationToken = default);
}
