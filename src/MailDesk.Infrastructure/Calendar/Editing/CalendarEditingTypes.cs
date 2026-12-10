using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using NodaTime;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>一次編輯涉及的欄位：看到的值與改成的值不同的欄位、實際寫入的欄位，或與他人的修改分歧的欄位。</summary>
public enum CalendarFieldKind
{
    Summary,
    Location,
    Description,

    /// <summary>開始、結束、全天與時區一起算一個欄位。</summary>
    Time,

    /// <summary>顯示為忙碌或空閒。</summary>
    Transparency,

    Guests,
    Alarms,
    Recurrence,
}

/// <summary>在一份原文上套用一次編輯的結果。</summary>
public enum CalendarApplyStatus
{
    /// <summary>有寫入：結果的原文是新的內容，或要刪除整個資源。</summary>
    Applied,

    /// <summary>每個改變的欄位都已是改成的值：不寫入、不遞增序號、不寄邀請。</summary>
    AlreadyApplied,

    /// <summary>
    /// 至少一個改變的欄位的目前的值既不是看到的值也不是改成的值（他人修改了同一個欄位）：不寫入，由使用者選擇覆寫或放棄。
    /// 刪除時是目標的任何欄位已不是看到的值。
    /// </summary>
    Diverged,

    /// <summary>原文中沒有這個事件，或那一次發生已不存在（被刪除、事件已不是重複的）。</summary>
    NotFound,

    /// <summary>我的角色或欄位的狀態不允許這個修改（唯讀、來賓改提醒與顯示為以外的欄位、改不能表示的規則或提醒）。</summary>
    NotAllowed,

    /// <summary>這個範圍不能用於這個修改（例如規則不能整體移到其他日期、多個規則的分割、改規則時只有這一次、來賓的這一次及之後）。</summary>
    ScopeNotAvailable,

    /// <summary>改成的值不合規則（結束早於開始、位址無效、提醒太多、時區不存在、規則的值超出範圍等）。</summary>
    InvalidFields,

    /// <summary>原文無法解讀（結構錯誤、值無法讀取、太大）。</summary>
    Unreadable,
}

/// <summary>套用的結果。</summary>
/// <param name="Status">結果。</param>
/// <param name="Text">有寫入時是新的原文（CRLF 分行）；刪除整個資源或沒有寫入時為 <see langword="null"/>。</param>
public sealed record CalendarApplyResult(CalendarApplyStatus Status, string? Text = null)
{
    /// <summary>要刪除整個資源（<see cref="Text"/> 為 <see langword="null"/>）。</summary>
    public bool DeletesResource { get; init; }

    /// <summary>已分歧時，目前的值既不是看到的值也不是改成的值的欄位。</summary>
    public IReadOnlyList<CalendarFieldKind> DivergedFields { get; init; } = [];

    /// <summary>實際寫入的欄位：決定要寄的邀請；早已套用與沒有寫入時是空的。</summary>
    public IReadOnlyList<CalendarFieldKind> ChangedFields { get; init; } = [];
}

/// <summary>
/// 分割系列（這一次及之後）的結果：<see cref="Original"/> 是截止之後的原系列，<see cref="Remainder"/> 是剩下的部分（新的資源、新的 <c>UID</c>）。
/// 兩者以目標的同一次比較決定結果。
/// </summary>
/// <param name="Status">兩者共同的結果。</param>
/// <param name="Original">原系列的新原文；沒有寫入時為 <see langword="null"/>。</param>
/// <param name="Remainder">新資源的原文；沒有寫入時為 <see langword="null"/>。</param>
public sealed record CalendarSplitResult(CalendarApplyStatus Status, string? Original, string? Remainder)
{
    /// <summary>已分歧時的欄位。</summary>
    public IReadOnlyList<CalendarFieldKind> DivergedFields { get; init; } = [];

    /// <summary>剩下的部分相對於原系列改變的欄位（截止本身不列入）。</summary>
    public IReadOnlyList<CalendarFieldKind> ChangedFields { get; init; } = [];
}

/// <summary>
/// 編輯的情境。引擎沒有儲存、網路與時鐘：這些都由呼叫端傳入。
/// </summary>
/// <param name="MyAddresses">我的位址：帳號的每個身分與行事曆使用者位址（可以帶 <c>mailto:</c>，也可以是其他形式的網址）。</param>
/// <param name="Organizer">第一次加入來賓時寫入的主辦人（行事曆帳號的身分：名稱與位址）；沒有時不能加入來賓。</param>
/// <param name="Now">建立意圖的時刻：寫入的 <c>DTSTAMP</c>、<c>CREATED</c> 與 <c>LAST-MODIFIED</c>；同一筆意圖重新套用時傳入同一個值。</param>
/// <param name="CalendarWritable">行事曆是自己的、可以寫入。</param>
/// <param name="MaxAlarms">提醒的數量上限。</param>
/// <param name="WriteNoAlarmPlaceholder">提醒全部移除時寫入沒有動作的提醒佔位，讓伺服器不套用它自己的預設提醒。</param>
/// <param name="Force">以我的修改覆寫：不比較看到的值，改變的欄位一律寫成改成的值（目標不存在時仍然找不到）。</param>
public sealed record CalendarEditContext(
    IReadOnlyList<string> MyAddresses,
    InvitePerson? Organizer,
    DateTimeOffset Now,
    bool CalendarWritable,
    int MaxAlarms = 5,
    bool WriteNoAlarmPlaceholder = false,
    bool Force = false)
{
    /// <summary>
    /// 本機時區：浮動與全天的系列以 UTC 寫的 <c>UNTIL</c> 換到這個時區的牆上時間與日期，與檢視的展開相同（截止那一天附近不會差一天）。
    /// 沒有時以 UTC 解讀。
    /// </summary>
    public DateTimeZone? LocalZone { get; init; }
}

/// <summary>一次編輯：目標、範圍、看到的值與改成的值。</summary>
/// <param name="Uid">事件的 <c>UID</c>。</param>
/// <param name="Occurrence">目標：重複事件的那一次（<c>RECURRENCE-ID</c> 的形式）；不重複的事件為 <see langword="null"/>。</param>
/// <param name="Scope">範圍。</param>
/// <param name="Seen">看到的值：讀出事件時的欄位。</param>
/// <param name="Changed">改成的值。</param>
/// <param name="SeriesStart">
/// 讀出事件時系列的開始（<see cref="CalendarEventSnapshot.SeriesStart"/>）。以「所有的發生」移動重複事件某一次的時間時必須有它：
/// 引擎以它分辨系列是否已經被這筆編輯移動過（移動的距離剛好是重複的間隔，例如每天的系列移到隔天時，只看那一次發生無法分辨），
/// 沒有時不套用（改成的值不合法）。其他編輯用不到它。
/// </param>
public sealed record CalendarEventUpdate(
    string Uid,
    CalendarTime? Occurrence,
    CalendarEditScope Scope,
    CalendarEventFields Seen,
    CalendarEventFields Changed,
    CalendarTime? SeriesStart = null);

/// <summary>讀出的事件：可以編輯的欄位與可以做的事（與儲存無關的部分）。</summary>
/// <param name="Uid">事件的 <c>UID</c>。</param>
/// <param name="Occurrence">目標：重複事件的那一次；不重複的事件為 <see langword="null"/>。</param>
/// <param name="Role">我的角色。</param>
/// <param name="IsRecurring">事件屬於重複的系列。</param>
/// <param name="IsException">目標有自己的例外。</param>
/// <param name="IsFirstOccurrence">目標是系列的第一次發生；不重複的事件也是。</param>
/// <param name="Fields">目標的欄位值：例外時是例外的值，否則是系列的值，時間是那一次的開始與結束。</param>
/// <param name="RecurrenceEditable">重複規則可以編輯（不重複的事件也可以加上規則）。</param>
/// <param name="RecurrenceText">規則不能表示時原文的規則（多個以換行分隔）；其他情形為 <see langword="null"/>。</param>
/// <param name="AlarmsEditable">提醒可以編輯。</param>
/// <param name="CanSplit">可以選「這一次及之後」。</param>
/// <param name="CanMoveSeriesDates">以「所有的發生」或「這一次及之後」移動到其他日期是可以的。</param>
public sealed record CalendarEventSnapshot(
    string Uid,
    CalendarTime? Occurrence,
    CalendarEventRole Role,
    bool IsRecurring,
    bool IsException,
    bool IsFirstOccurrence,
    CalendarEventFields Fields,
    bool RecurrenceEditable,
    string? RecurrenceText,
    bool AlarmsEditable,
    bool CanSplit,
    bool CanMoveSeriesDates)
{
    /// <summary>系列的開始（<c>DTSTART</c>）；不重複的事件為 <see langword="null"/>。編輯時傳回 <see cref="CalendarEventUpdate.SeriesStart"/>。</summary>
    public CalendarTime? SeriesStart { get; init; }

    /// <summary>
    /// 系列有 <c>THISANDFUTURE</c> 的例外：以「所有的發生」改時間（移動或改長度）不可以，以「這一次及之後」做任何修改也不可以
    /// （這一次及之後的刪除不受影響）。
    /// </summary>
    public bool SeriesTimesLocked { get; init; }

    /// <summary>
    /// 目標是 <c>THISANDFUTURE</c> 的例外本身（範圍的起點）：以「只有這一次」修改或刪除都不可以，兩者都會改到之後的發生。
    /// </summary>
    public bool ThisOccurrenceLocked { get; init; }
}
