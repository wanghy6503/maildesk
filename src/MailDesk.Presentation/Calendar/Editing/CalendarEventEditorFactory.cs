using MailDesk.Core.Calendar;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Contacts;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Calendar.Editing;

/// <summary>事件編輯器需要的服務。</summary>
/// <param name="Editing">事件的讀取、建立、修改與刪除。</param>
/// <param name="TimeZones">時區的清單與換算。</param>
/// <param name="Suggestions">來賓欄位的自動完成（與撰寫的收件者相同的來源）。</param>
/// <param name="Confirmations">捨棄修改與刪除的確認（主視窗的對話框）。</param>
/// <param name="Time">現在的時間（新事件的預設開始）。</param>
public sealed record CalendarEditorServices(
    ICalendarEditing Editing,
    ICalendarTimeZones TimeZones,
    IRecipientSuggestions Suggestions,
    ConfirmationService Confirmations,
    TimeProvider Time)
{
    /// <summary>通訊錄的群組：來賓的自動完成列出群組並展開為成員；沒有時不列出群組。</summary>
    public IContactGroupDirectory? Groups { get; init; }

    /// <summary>來賓的「提議新時間」（開啟時間的選擇並寄出提議）；沒有時不提供這個入口。</summary>
    public Func<EditableCalendarEvent, Task>? ProposeNewTime { get; init; }

    /// <summary>以短暫通知說明結果（例如「已儲存」）；預設不顯示。</summary>
    public Action<string>? ShowNotice { get; init; }

    /// <summary>非預期的失敗（記錄用）；預設忽略。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}

/// <summary>
/// 建立事件編輯器：新事件（工具列的「新增事件」、從時間格建立）與既有的事件（詳情的「編輯」、F2）。
/// 編輯器的 <see cref="CalendarEventEditorViewModel.Saved"/> 在建立、修改或刪除排入待送出之後引發，
/// <see cref="CalendarEventEditorViewModel.Closed"/> 在編輯器關閉時引發（儲存之後、取消、捨棄修改）。
/// </summary>
public sealed class CalendarEventEditorFactory
{
    private readonly CalendarEditorServices _services;

    public CalendarEventEditorFactory(CalendarEditorServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <summary>
    /// 編輯既有的事件：<paramref name="occurrence"/> 是重複事件的那一次（<see cref="CalendarOccurrence.RecurrenceId"/>），不重複時為 <see langword="null"/>。
    /// 事件已不存在、或我的角色是唯讀時傳回 <see langword="null"/>（唯讀的事件不開啟編輯器）。
    /// </summary>
    public async Task<CalendarEventEditorViewModel?> OpenAsync(CalendarResourceId resource, CalendarTime? occurrence, CancellationToken cancellationToken = default)
    {
        EditableCalendarEvent? target = await _services.Editing.LoadAsync(resource, occurrence, cancellationToken);
        if (target is null || target.Role == CalendarEventRole.ReadOnly)
        {
            return null;
        }

        IReadOnlyList<CalendarInfo> calendars = await _services.Editing.GetWritableCalendarsAsync(cancellationToken);
        return CalendarEventEditorViewModel.ForEvent(_services, target, calendars);
    }

    /// <summary>
    /// 新事件。<paramref name="start"/> 與 <paramref name="end"/> 是檢視中選取的時間格（全天列與月的格子是日期，結束不含）；
    /// 沒有時是目前時間之後的下一個半小時、長度 1 小時。時區是本機，行事曆是預設的行事曆，計時的事件有開始前 10 分鐘的提醒。
    /// </summary>
    public async Task<CalendarEventEditorViewModel> CreateAsync(CalendarTime? start = null, CalendarTime? end = null, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<CalendarInfo> calendars = await _services.Editing.GetWritableCalendarsAsync(cancellationToken);
        CalendarId? calendar = await _services.Editing.GetDefaultCalendarAsync(cancellationToken);
        return CalendarEventEditorViewModel.ForNew(_services, calendars, calendar, start, end);
    }
}
