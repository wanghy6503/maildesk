using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Calendar;

/// <summary>
/// 事件詳情中發生的查詢結果沒有的欄位：描述、主辦人、與會者、原時區的名稱與重複規則。由事件的原文解析而來。
/// </summary>
public sealed record CalendarEventDetails
{
    /// <summary>描述的純文字；沒有時是空字串。</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>主辦人；沒有時為 <see langword="null"/>。</summary>
    public InvitePerson? Organizer { get; init; }

    /// <summary>與會者，依原文中的順序。</summary>
    public IReadOnlyList<CalendarAttendee> Attendees { get; init; } = [];

    /// <summary>開始的原時區的名稱（原文中的寫法）；全天、浮動或沒有時區時為 <see langword="null"/>。</summary>
    public string? TimeZone { get; init; }

    /// <summary>系列的重複規則（<c>RRULE</c> 的值）；不重複、或只以 <c>RDATE</c> 重複時為 <see langword="null"/>。</summary>
    public string? RecurrenceRule { get; init; }

    /// <summary>系列的第一次發生的日期（本機）；規則沒有寫明星期或日期時以它補足摘要。不重複時為 <see langword="null"/>。</summary>
    public DateOnly? SeriesStart { get; init; }
}

/// <summary>讀取一次發生的詳情；可以從任何執行緒呼叫。</summary>
public interface ICalendarEventDetailsSource
{
    /// <summary>那一次發生所屬的事件元件（例外優先，其次是系列）的詳情；資源已不存在或無法解讀時為 <see langword="null"/>。</summary>
    Task<CalendarEventDetails?> GetAsync(CalendarOccurrence occurrence, CancellationToken cancellationToken = default);
}

/// <summary>行事曆的檢視需要的服務。</summary>
/// <param name="Occurrences">時間視窗中的發生（展開在背景執行）。</param>
/// <param name="Calendars">同步下來的行事曆清單。</param>
/// <param name="Display">本機的顏色與隱藏。</param>
/// <param name="Sync">行事曆的同步：開啟檢視時、重新整理與狀態。</param>
/// <param name="Details">事件的詳情。</param>
/// <param name="Accounts">帳號的名稱與清單（沒有開啟同步的帳號的提示）。</param>
/// <param name="Workspace">工作脈絡：行事曆取代清單與閱讀區的顯示。</param>
/// <param name="Time">現在的時間與本機時區（排版、今天、目前時間線）。</param>
/// <param name="Ui">介面執行緒的同步內容；查詢的結果與變更通知轉到這裡。</param>
public sealed record CalendarServices(
    ICalendarOccurrenceQuery Occurrences,
    ICalendarDirectory Calendars,
    ICalendarDisplaySettings Display,
    ICalendarSync Sync,
    ICalendarEventDetailsSource Details,
    IMailboxDirectory Accounts,
    WorkspaceContext Workspace,
    TimeProvider Time,
    SynchronizationContext Ui)
{
    /// <summary>一週的第一天；預設取自介面語言的文化。</summary>
    public DayOfWeek FirstDayOfWeek { get; init; } = System.Globalization.CultureInfo.CurrentUICulture.DateTimeFormat.FirstDayOfWeek;

    /// <summary>開啟地點與描述中的連結（經過連結的確認）；沒有時連結只是文字。</summary>
    public Func<string, Task>? OpenLink { get; init; }

    /// <summary>開啟帳號設定（沒有開啟行事曆同步的帳號的提示）；沒有時提示不提供按鈕。</summary>
    public Action<AccountId>? OpenAccountSettings { get; init; }

    /// <summary>事件的編輯器（新增事件、編輯既有的事件）；沒有事件的編輯服務時為 <see langword="null"/>，行事曆只能檢視。</summary>
    public CalendarEventEditorFactory? Editor { get; init; }

    /// <summary>來賓的「提議新時間」（選擇時間並寄給主辦人）；沒有時詳情不提供這個動作。</summary>
    public Func<EditableCalendarEvent, Task>? ProposeNewTime { get; init; }

    /// <summary>
    /// 事件的讀取與修改：拖曳與鍵盤的移動、調整與刪除直接使用它（新增與編輯經過 <see cref="Editor"/>）。
    /// 沒有時（或沒有 <see cref="TimeZones"/> 時）事件不能拖曳或以鍵盤移動，也不能從檢視刪除。
    /// </summary>
    public ICalendarEditing? Editing { get; init; }

    /// <summary>牆上時間與確切時刻的換算（放下的位置是本機時區的牆上時間）；沒有時事件不能拖曳或以鍵盤移動。</summary>
    public ICalendarTimeZones? TimeZones { get; init; }

    /// <summary>行事曆的復原堆疊：工作區是行事曆時的復原與重做，以及短暫通知的「復原」；沒有時兩者都不可用。</summary>
    public ICalendarUndo? Undo { get; init; }

    /// <summary>刪除的確認（主視窗的對話框）；沒有時不能從檢視刪除事件。</summary>
    public Feedback.ConfirmationService? Confirmations { get; init; }

    /// <summary>顯示帶有動作的短暫通知（移動、刪除與儲存之後的「復原」）；沒有時改以 <see cref="ShowNotice"/> 只說明結果。</summary>
    public Action<Feedback.Toast>? ShowToast { get; init; }

    /// <summary>以短暫通知說明一件事（例如要前往的事件已不在行事曆中）；預設不顯示。</summary>
    public Action<string>? ShowNotice { get; init; }

    /// <summary>讀取或動作的非預期失敗（記錄用）；預設忽略。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}
