using MailDesk.Core.Calendar;

namespace MailDesk.Presentation.Calendar;

/// <summary>行事曆中的一次發生：要顯示的事件與它在時間上的位置。</summary>
/// <param name="Calendar">事件所在的行事曆。</param>
/// <param name="Resource">事件的資源。</param>
/// <param name="RecurrenceId">這一次在系列中的識別；不重複的事件，或不知道是哪一次時為 <see langword="null"/>。</param>
/// <param name="StartsAt">這一次開始的時刻：檢視以它決定要顯示的期間（不需要先展開系列）。</param>
public sealed record CalendarOccurrenceTarget(CalendarId Calendar, CalendarResourceId Resource, CalendarTime? RecurrenceId, DateTimeOffset StartsAt);

/// <summary>
/// 在行事曆中顯示某一次發生：切換到行事曆檢視、跳到那一次所在的期間並選取它。邀請卡片的「在行事曆中檢視」與衝突的標題以它前往。
/// 只能在介面執行緒上呼叫；找不到那一次時停在 <see cref="CalendarOccurrenceTarget.StartsAt"/> 所在的期間。
/// </summary>
public interface ICalendarOccurrenceNavigator
{
    /// <summary>在行事曆中顯示這一次發生。</summary>
    void ShowOccurrence(CalendarOccurrenceTarget target);
}
