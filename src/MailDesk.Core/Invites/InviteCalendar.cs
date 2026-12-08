using MailDesk.Core.Calendar;

namespace MailDesk.Core.Invites;

/// <summary>邀請在行事曆中的一次發生：卡片以它在行事曆中檢視，衝突的檢查也以它為時段。</summary>
/// <param name="RecurrenceId">這一次在系列中的識別（與 <c>RECURRENCE-ID</c> 的形式相同）；不重複的事件為 <see langword="null"/>。</param>
/// <param name="StartsAt">開始的時刻（全天與浮動的以本機時區解讀）。</param>
/// <param name="EndsAt">結束的時刻。</param>
/// <param name="IsAllDay">全天的事件。</param>
public sealed record InviteOccurrence(CalendarTime? RecurrenceId, DateTimeOffset StartsAt, DateTimeOffset EndsAt, bool IsAllDay);

/// <summary>
/// 邀請與帳號的行事曆的關係：我的副本、時間衝突與可以加入的行事曆。只有帳號開啟了行事曆同步時才有；
/// 沒有開啟時 <see cref="MessageInvite.Calendar"/> 為 <see langword="null"/>，卡片與沒有行事曆時相同。
/// </summary>
public sealed record InviteCalendar
{
    /// <summary>衝突列出的上限；其餘只計入 <see cref="ConflictCount"/>。</summary>
    public const int ListedConflicts = 3;

    /// <summary>我的副本（擁有者是自己的行事曆中相同 <c>UID</c> 的資源）；沒有時為 <see langword="null"/>。</summary>
    public CalendarCopy? Copy { get; init; }

    /// <summary>
    /// 邀請的時段：系列是現在起的下一次發生（正在進行的也算），只針對某一次的是那一次，不重複的是事件本身（可能已經過去）；
    /// 系列已經結束或無法解讀時為 <see langword="null"/>。
    /// </summary>
    public InviteOccurrence? Occurrence { get; init; }

    /// <summary>
    /// 與邀請的時段重疊的發生，依開始時刻排序，最多 <see cref="ListedConflicts"/> 個。只在方法是邀請或更新、我的答案還不是接受或拒絕、
    /// 時段還沒有過去而且不是全天時檢查；其他情形是空的。
    /// </summary>
    public IReadOnlyList<CalendarOccurrence> Conflicts { get; init; } = [];

    /// <summary>衝突的總數。</summary>
    public int ConflictCount { get; init; }

    /// <summary>
    /// 回覆時可以同時加入的行事曆（自己的、可寫入的，依排列順序）：只在沒有我的副本、而且邀請可以回覆時列出；其他情形是空的。
    /// </summary>
    public IReadOnlyList<CalendarInfo> Calendars { get; init; } = [];

    /// <summary>預設選擇的行事曆：這個帳號上次加入時選擇的（仍可寫入時），否則是 <see cref="Calendars"/> 的第一個；沒有可以加入的行事曆時為 <see langword="null"/>。</summary>
    public CalendarId? DefaultCalendar { get; init; }
}
