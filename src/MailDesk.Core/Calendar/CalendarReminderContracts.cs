namespace MailDesk.Core.Calendar;

/// <summary>
/// 一個要通知的提醒：某一次發生的一個觸發時間，加上通知需要的事件內容。
/// 同一次發生的同一個觸發時間只通知一次；事件被移動而觸發時間改變時是新的提醒。
/// </summary>
public sealed record CalendarReminder
{
    /// <summary>事件所在的行事曆。</summary>
    public required CalendarId Calendar { get; init; }

    /// <summary>事件的資源。</summary>
    public required CalendarResourceId Resource { get; init; }

    /// <summary>事件的 <c>UID</c>。</summary>
    public required string Uid { get; init; }

    /// <summary>那一次發生的識別（系列中原本的開始）；不重複的事件為 <see langword="null"/>。</summary>
    public CalendarTime? RecurrenceId { get; init; }

    /// <summary>提醒的觸發時刻（稍後提醒的也是原本的觸發時刻）。</summary>
    public required DateTimeOffset TriggerAt { get; init; }

    /// <summary>那一次發生的開始（原本的形式）。</summary>
    public required CalendarTime Start { get; init; }

    /// <summary>那一次發生的結束（全天的結束日不含）。</summary>
    public required CalendarTime End { get; init; }

    /// <summary>開始的確切時刻（全天與浮動的以本機時區解讀）。</summary>
    public required DateTimeOffset StartsAt { get; init; }

    /// <summary>結束的確切時刻。</summary>
    public required DateTimeOffset EndsAt { get; init; }

    /// <summary>標題；沒有時是空字串。</summary>
    public string Summary { get; init; } = string.Empty;

    /// <summary>地點；沒有時是空字串。</summary>
    public string Location { get; init; } = string.Empty;

    /// <summary>全天的事件。</summary>
    public bool IsAllDay => Start.Kind == CalendarTimeKind.Date;
}

/// <summary>到了要通知的提醒。</summary>
/// <remarks>
/// <see cref="Reminders"/> 是準時到的提醒（含稍後提醒到期的），每個各自通知；
/// <see cref="Missed"/> 是應用程式沒有執行或電腦睡眠而錯過、那一次發生還沒結束的提醒，合併通知。
/// 錯過而那一次已經結束的提醒不在其中（記為已通知，不再提醒）。
/// </remarks>
public sealed class CalendarRemindersDueEventArgs : EventArgs
{
    /// <param name="reminders">準時到的提醒，依觸發時刻排序。</param>
    /// <param name="missed">錯過的提醒，依觸發時刻排序。</param>
    public CalendarRemindersDueEventArgs(IReadOnlyList<CalendarReminder> reminders, IReadOnlyList<CalendarReminder> missed)
    {
        ArgumentNullException.ThrowIfNull(reminders);
        ArgumentNullException.ThrowIfNull(missed);
        Reminders = reminders;
        Missed = missed;
    }

    /// <summary>準時到的提醒，每個各自通知。</summary>
    public IReadOnlyList<CalendarReminder> Reminders { get; }

    /// <summary>錯過、那一次發生還沒結束的提醒，合併成一則通知。</summary>
    public IReadOnlyList<CalendarReminder> Missed { get; }
}

/// <summary>
/// 行事曆提醒的排程：自己的、沒有隱藏的行事曆中，沒有取消、我沒有拒絕的發生的顯示與音效提醒，到了觸發時間時引發 <see cref="Due"/>。
/// 已通知與稍後提醒記錄在資料庫，重新啟動與重新計算不重複通知。只讀取本機的資料（還原後的暫停期間照常提醒）。
/// </summary>
/// <remarks>可以從任何執行緒呼叫；<see cref="Due"/> 在背景執行緒上引發，引發之前提醒已經記為已通知。</remarks>
public interface ICalendarReminders
{
    /// <summary>有提醒到了；在背景執行緒上引發。</summary>
    event EventHandler<CalendarRemindersDueEventArgs>? Due;

    /// <summary>開始排程：第一次計算時處理錯過的提醒。重複呼叫不做任何事。</summary>
    void Start();

    /// <summary>重新計算：系統從睡眠恢復、時間或時區改變時呼叫；睡眠跨過的提醒依錯過的規則處理。</summary>
    void Reevaluate();

    /// <summary>
    /// 稍後提醒：到 <paramref name="until"/> 時再通知一次這個提醒（那一次發生已經開始或結束也一樣）。記錄在資料庫，重新啟動之後仍有效。
    /// </summary>
    /// <param name="reminder">已經通知過的提醒。</param>
    /// <param name="until">再提醒的時刻。</param>
    /// <param name="cancellationToken">取消。</param>
    Task SnoozeAsync(CalendarReminder reminder, DateTimeOffset until, CancellationToken cancellationToken = default);
}

/// <summary>行事曆提醒的設定：使用者在通知設定中的「行事曆提醒」。關閉時不排程，也不記錄已通知。</summary>
/// <remarks>可以從任何執行緒讀取；<see cref="Changed"/> 可能在任何執行緒上引發。</remarks>
public interface ICalendarReminderSettings
{
    /// <summary>行事曆提醒開啟（預設開啟）。</summary>
    bool Enabled { get; }

    /// <summary><see cref="Enabled"/> 改變之後引發。</summary>
    event EventHandler? Changed;
}
