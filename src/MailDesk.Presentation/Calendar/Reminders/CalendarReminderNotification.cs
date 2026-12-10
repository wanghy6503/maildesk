using MailDesk.Core.Calendar;

namespace MailDesk.Presentation.Calendar.Reminders;

/// <summary>行事曆提醒的通知上的一個按鈕。</summary>
/// <param name="Id">動作的識別字（英文、不含空白），按下時原樣回報。</param>
/// <param name="Label">按鈕上的文字（已在地化）。</param>
public sealed record CalendarReminderAction(string Id, string Label);

/// <summary>行事曆提醒的通知動作的識別字。按通知本身是 <see cref="Open"/>。</summary>
public static class CalendarReminderActions
{
    /// <summary>按通知本身：顯示主視窗、切到行事曆並選取那一次發生。</summary>
    public const string Open = "open";

    /// <summary>稍後提醒。</summary>
    public const string Snooze = "snooze";

    /// <summary>稍後提醒的選擇欄位的識別字：使用者選的選項（<see cref="CalendarReminderChoice.Id"/>）隨動作一起回報。</summary>
    public const string SnoozeInput = "snoozeUntil";

    /// <summary>稍後提醒的選項「開始時」；其他選項的識別字是分鐘數。</summary>
    public const string SnoozeUntilStart = "start";
}

/// <summary>稍後提醒的一個選項。</summary>
/// <param name="Id">選項的識別字：分鐘數，或 <see cref="CalendarReminderActions.SnoozeUntilStart"/>。</param>
/// <param name="Label">顯示的文字（已在地化）。</param>
public sealed record CalendarReminderChoice(string Id, string Label);

/// <summary>
/// 一則要顯示的行事曆提醒的通知。文字都已在地化並套用隱私選項，呈現層只負責顯示與回報動作。
/// </summary>
/// <param name="Tag">這則通知的識別字；移除與回報動作都以它指稱，同一次執行中唯一。</param>
/// <param name="Reminders">這則通知涵蓋的提醒；合併的錯過提醒有多個，依觸發時刻排序。</param>
/// <param name="Title">第一行。</param>
/// <param name="Body">其餘的行，依序；是空的時只有第一行。</param>
/// <param name="Actions">按鈕（稍後提醒）；合併的通知沒有（按通知本身就是開啟）。</param>
/// <param name="Sound">顯示時發出預設音效；為否時無聲。</param>
public sealed record CalendarReminderNotification(
    string Tag,
    IReadOnlyList<CalendarReminder> Reminders,
    string Title,
    IReadOnlyList<string> Body,
    IReadOnlyList<CalendarReminderAction> Actions,
    bool Sound)
{
    /// <summary>稍後提醒的選項，第一個是預設；沒有時「稍後提醒」是固定的長度。</summary>
    public IReadOnlyList<CalendarReminderChoice> SnoozeChoices { get; init; } = [];

    /// <summary>合併的錯過提醒。</summary>
    public bool IsMerged => Reminders.Count > 1;
}

/// <summary>使用者按了行事曆提醒的通知或它的按鈕。</summary>
public sealed class CalendarReminderActivatedEventArgs : EventArgs
{
    /// <param name="tag">通知的識別字。</param>
    /// <param name="action">動作的識別字；按通知本身是 <see cref="CalendarReminderActions.Open"/>。</param>
    /// <param name="choice">稍後提醒選的選項（<see cref="CalendarReminderChoice.Id"/>）；沒有選擇欄位時為 <see langword="null"/>。</param>
    public CalendarReminderActivatedEventArgs(string tag, string action, string? choice = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        ArgumentException.ThrowIfNullOrEmpty(action);
        Tag = tag;
        Action = action;
        Choice = choice;
    }

    /// <summary>通知的識別字。</summary>
    public string Tag { get; }

    /// <summary>動作的識別字。</summary>
    public string Action { get; }

    /// <summary>稍後提醒選的選項；沒有時為 <see langword="null"/>。</summary>
    public string? Choice { get; }
}

/// <summary>
/// 行事曆提醒的系統通知的呈現，由外觀層實作（Windows 的通知）。與新郵件通知分開：只處理、只移除行事曆提醒的通知。
/// 只在應用程式執行中處理動作；應用程式結束前以 <see cref="RemoveAll"/> 清掉通知中心裡行事曆提醒的通知。
/// </summary>
/// <remarks>所有成員都在介面執行緒上呼叫，<see cref="Activated"/> 也在介面執行緒上引發。</remarks>
public interface ICalendarReminderPresenter
{
    /// <summary>顯示一則通知；同一個識別字已經顯示過時取代它。失敗只記錄，不擲例外。</summary>
    void Show(CalendarReminderNotification notification);

    /// <summary>移除一則通知（包含通知中心裡的）；不存在時不做任何事。</summary>
    void Remove(string tag);

    /// <summary>移除通知中心裡所有行事曆提醒的通知。</summary>
    void RemoveAll();

    /// <summary>使用者按了通知或它的按鈕。</summary>
    event EventHandler<CalendarReminderActivatedEventArgs>? Activated;
}
