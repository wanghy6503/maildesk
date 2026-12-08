using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Calendar;

/// <summary>行事曆在本機的識別碼。</summary>
public readonly record struct CalendarId(long Value);

/// <summary>行事曆資源（伺服器上的一個 <c>.ics</c>）在本機的識別碼。</summary>
public readonly record struct CalendarResourceId(long Value);

/// <summary>時間視窗：包含開始、不包含結束（半開區間），所以背對背的兩段時間不重疊。</summary>
/// <param name="Start">開始的時刻。</param>
/// <param name="End">結束的時刻；必須晚於開始。</param>
public readonly record struct CalendarWindow(DateTimeOffset Start, DateTimeOffset End)
{
    /// <summary>
    /// 一段時間是否落在視窗中：兩段半開區間重疊；長度為零的時間（開始等於結束）在視窗的開始之後、結束之前（含開始）時也算，
    /// 否則剛好在視窗開始的那一刻發生的事件會被漏掉。
    /// </summary>
    public bool Overlaps(DateTimeOffset start, DateTimeOffset end) => start < End && (end > Start || (end == start && start >= Start));
}

/// <summary>行事曆的擁有者：只有確定是自己的行事曆會被寫入回覆狀態，也只有它參與衝突的檢查。</summary>
public enum CalendarOwnership
{
    /// <summary>伺服器沒有回報，也無法由位置判斷。</summary>
    Unknown,

    /// <summary>目前登入的使用者的行事曆。</summary>
    Mine,

    /// <summary>別人共用進來的行事曆。</summary>
    Others,
}

/// <summary>展開的完整程度：重複太頻繁的系列只展開一部分或只有第一次，介面據此標示。</summary>
public enum CalendarExpansion
{
    /// <summary>視窗中的每一次發生都在結果中。</summary>
    Complete,

    /// <summary>超過展開的上限，只有一部分的發生。</summary>
    Partial,

    /// <summary>以秒或分鐘重複的系列，只有第一次發生。</summary>
    FirstOnly,
}

/// <summary>檢視與衝突檢查需要的行事曆資訊。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="Account">所屬的帳號。</param>
/// <param name="Name">名稱。</param>
/// <param name="Color">要顯示的顏色（本機設定的優先，其次伺服器的），<c>#RRGGBB</c>；都沒有時為 <see langword="null"/>，由介面依識別碼選擇。</param>
/// <param name="IsHidden">使用者在檢視中隱藏了它。</param>
/// <param name="IsReadOnly">不能寫入。</param>
/// <param name="Ownership">擁有者。</param>
public sealed record CalendarInfo(
    CalendarId Id,
    AccountId Account,
    string Name,
    string? Color,
    bool IsHidden,
    bool IsReadOnly,
    CalendarOwnership Ownership);

/// <summary>同步下來的行事曆清單；行事曆的同步負責實作。</summary>
public interface ICalendarDirectory
{
    /// <summary>行事曆、它們的顏色、隱藏與擁有者有任何改變時引發；可能在任何執行緒上引發。</summary>
    event EventHandler? Changed;

    /// <summary>所有同步下來的行事曆，依帳號的排列與行事曆的排列。</summary>
    Task<IReadOnlyList<CalendarInfo>> GetCalendarsAsync(CancellationToken cancellationToken = default);
}

/// <summary>視窗中的一次發生，帶有檢視與衝突檢查需要的欄位。</summary>
public sealed record CalendarOccurrence
{
    /// <summary>來源的資源。</summary>
    public required CalendarResourceId Resource { get; init; }

    /// <summary>所在的行事曆。</summary>
    public required CalendarId Calendar { get; init; }

    /// <summary>事件的 <c>UID</c>。</summary>
    public required string Uid { get; init; }

    /// <summary>
    /// 這一次發生的識別（系列中原本的開始時間，與 <c>RECURRENCE-ID</c> 的形式相同）；不重複的事件為 <see langword="null"/>。
    /// 「前往某一次發生」與只針對某一次的回覆以它指稱。
    /// </summary>
    public CalendarTime? RecurrenceId { get; init; }

    /// <summary>開始（原本的形式：確切時刻、全天的日期或浮動時間）。</summary>
    public required CalendarTime Start { get; init; }

    /// <summary>結束（全天的結束日不含）。</summary>
    public required CalendarTime End { get; init; }

    /// <summary>開始的確切時刻：全天與浮動的以查詢時的本機時區解讀，供排版與重疊的比較。</summary>
    public required DateTimeOffset StartsAt { get; init; }

    /// <summary>結束的確切時刻（全天的是結束日的本機午夜）。</summary>
    public required DateTimeOffset EndsAt { get; init; }

    /// <summary>全天的事件。</summary>
    public bool IsAllDay => Start.Kind == CalendarTimeKind.Date;

    public string Summary { get; init; } = string.Empty;

    public string Location { get; init; } = string.Empty;

    public CalendarEventStatus Status { get; init; }

    public CalendarTransparency Transparency { get; init; }

    /// <summary>我的回覆狀態；我不是與會者時為 <see langword="null"/>。</summary>
    public InviteParticipation? MyParticipation { get; init; }

    /// <summary>來自重複的系列。</summary>
    public bool IsRecurring { get; init; }

    /// <summary>這一次被例外取代（時間或內容與系列不同）。</summary>
    public bool IsException { get; init; }

    /// <summary>系列的展開是否完整。</summary>
    public CalendarExpansion Expansion { get; init; }

    /// <summary>資源有尚未同步到伺服器的變更。</summary>
    public bool HasUnsyncedChange { get; init; }
}

/// <summary>要列出哪些行事曆的發生。</summary>
/// <param name="Calendars">只列出這些行事曆；<see langword="null"/> 時是全部。</param>
/// <param name="IncludeHidden">也列出使用者隱藏的行事曆。</param>
public sealed record CalendarOccurrenceFilter(IReadOnlyCollection<CalendarId>? Calendars = null, bool IncludeHidden = false)
{
    /// <summary>沒有隱藏的所有行事曆（檢視的預設）。</summary>
    public static CalendarOccurrenceFilter Visible { get; } = new();
}

/// <summary>
/// 衝突檢查的條件：只看擁有者是自己、沒有隱藏的行事曆，排除全天、空閒、已取消、我已拒絕的發生，以及指定的 <c>UID</c>。
/// </summary>
/// <param name="ExcludedUid">要排除的事件（邀請本身）；沒有時為 <see langword="null"/>。</param>
public sealed record CalendarConflictCriteria(string? ExcludedUid);

/// <summary>
/// 依時間視窗取得所有行事曆的發生；重複事件的展開、上限與快取都在這裡。可以從任何執行緒呼叫，在背景執行並可以取消。
/// </summary>
public interface ICalendarOccurrenceQuery
{
    /// <summary>行事曆的內容改變（同步、寫入、隱藏或顏色）時引發；可能在任何執行緒上引發。檢視據此重新查詢。</summary>
    event EventHandler? Changed;

    /// <summary>視窗中的發生，依開始時刻排序（同時開始的依結束時刻、再依標題）。</summary>
    Task<IReadOnlyList<CalendarOccurrence>> GetOccurrencesAsync(
        CalendarWindow window,
        CalendarOccurrenceFilter filter,
        CancellationToken cancellationToken = default);

    /// <summary>與一個時段重疊的發生（半開區間），依 <paramref name="criteria"/> 排除；依開始時刻排序。</summary>
    Task<IReadOnlyList<CalendarOccurrence>> FindConflictsAsync(
        CalendarWindow slot,
        CalendarConflictCriteria criteria,
        CancellationToken cancellationToken = default);
}
