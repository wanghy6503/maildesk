namespace MailDesk.Core.Calendar;

/// <summary>重複事件的編輯範圍。</summary>
public enum CalendarEditScope
{
    /// <summary>只有指定的那一次：新增或修改那一次的例外。</summary>
    ThisOccurrence,

    /// <summary>那一次及之後：分割系列，原系列截止在那一次之前，之後的部分成為新的事件。</summary>
    ThisAndFollowing,

    /// <summary>所有的發生：修改系列（不重複的事件只有這個範圍）。</summary>
    AllOccurrences,
}

/// <summary>我對一個事件的角色，決定可以修改哪些欄位。</summary>
public enum CalendarEventRole
{
    /// <summary>不能修改：行事曆唯讀或不是自己的，或我既不是主辦人也不是與會者。</summary>
    ReadOnly,

    /// <summary>來賓：主辦人是別人而我是與會者；只能改提醒、顯示為與我的回覆，改時間改為提議新時間。</summary>
    Guest,

    /// <summary>主辦人：事件沒有主辦人（個人事件）或主辦人是我；可以改所有欄位。</summary>
    Organizer,
}

/// <summary>重複的頻率（介面可以表示的四種）。</summary>
public enum CalendarFrequency
{
    Daily,
    Weekly,
    Monthly,
    Yearly,
}

/// <summary>一週中的幾天（每週重複的星期）。</summary>
[Flags]
public enum CalendarWeekdays
{
    None = 0,
    Sunday = 1,
    Monday = 2,
    Tuesday = 4,
    Wednesday = 8,
    Thursday = 16,
    Friday = 32,
    Saturday = 64,
}

/// <summary>「第幾個星期幾」：序數 1 到 5，或 -1 表示最後一個。</summary>
/// <param name="Ordinal">序數。</param>
/// <param name="Day">星期幾。</param>
public readonly record struct CalendarNthWeekday(int Ordinal, DayOfWeek Day);

/// <summary>
/// 介面可以表示的重複規則：頻率、間隔、每週的星期、每月或每年的某日或第幾個星期幾，以及次數或截止日。
/// 不能以這個型別表示的規則（多個規則、<c>BYSETPOS</c>、<c>RDATE</c> 等）只能唯讀顯示，寫入時原文逐字保留。
/// </summary>
public sealed record CalendarRecurrenceRule
{
    /// <summary>頻率。</summary>
    public required CalendarFrequency Frequency { get; init; }

    /// <summary>間隔（1 到 999）。</summary>
    public int Interval { get; init; } = 1;

    /// <summary>每週重複的星期；只用於每週，其他頻率是 <see cref="CalendarWeekdays.None"/>。沒有時依開始日期的星期。</summary>
    public CalendarWeekdays Weekdays { get; init; }

    /// <summary>每月或每年的某日（1 到 31，或 -1 表示最後一天）；沒有時為 <see langword="null"/>。</summary>
    public int? MonthDay { get; init; }

    /// <summary>每月或每年的第幾個星期幾；沒有時為 <see langword="null"/>。與 <see cref="MonthDay"/> 最多一個有值。</summary>
    public CalendarNthWeekday? NthWeekday { get; init; }

    /// <summary>每年的月份（1 到 12）；只用於每年，沒有時依開始日期的月份。</summary>
    public int? Month { get; init; }

    /// <summary>重複的次數（1 到 999，包含第一次）；沒有時為 <see langword="null"/>。與 <see cref="Until"/> 最多一個有值。</summary>
    public int? Count { get; init; }

    /// <summary>截止（包含）：全天的事件是日期，計時的事件是確切的時刻；沒有時為 <see langword="null"/>。</summary>
    public CalendarTime? Until { get; init; }
}

/// <summary>一個可以表示的提醒：相對開始的時間（負的是開始之前；只有全天的事件可以是正的，例如當天上午 9 點）。</summary>
/// <param name="Offset">相對開始的時間。</param>
public readonly record struct CalendarAlarm(TimeSpan Offset);

/// <summary>
/// 事件可以編輯的欄位：看到的值與改成的值都以它表示。比較兩份欄位的方式（文字逐字、時間以確切的時刻、
/// 來賓以位址與角色的集合、提醒與規則以正規化的值），不以記錄的相等比較（清單是參考相等）。
/// </summary>
public sealed record CalendarEventFields
{
    /// <summary>標題；沒有時是空字串。</summary>
    public string Summary { get; init; } = string.Empty;

    /// <summary>地點；沒有時是空字串。</summary>
    public string Location { get; init; } = string.Empty;

    /// <summary>描述的純文字（換行是 LF）；沒有時是空字串。</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>開始：全天是日期，計時是確切的時刻（位移是時區在那個時刻的位移），原文是浮動時是浮動。</summary>
    public required CalendarTime Start { get; init; }

    /// <summary>結束：全天是不含的結束日；形式與開始相同。</summary>
    public required CalendarTime End { get; init; }

    /// <summary>
    /// 計時的事件的時區：時區資料庫的名稱（IANA）；全天與浮動為 <see langword="null"/>。
    /// 原文的時區無法以資料庫辨識（檔內的自訂時區）時是原文的名稱，介面照樣顯示、不改時間時不改它。
    /// </summary>
    public string? TimeZone { get; init; }

    /// <summary>顯示為忙碌或空閒。</summary>
    public CalendarTransparency Transparency { get; init; }

    /// <summary>來賓（不含主辦人自己），依原文的順序；我是主辦人時我的回覆不在其中。</summary>
    public IReadOnlyList<CalendarAttendee> Guests { get; init; } = [];

    /// <summary>可以表示的提醒，依時間先後。</summary>
    public IReadOnlyList<CalendarAlarm> Alarms { get; init; } = [];

    /// <summary>重複規則；不重複或規則不能表示時為 <see langword="null"/>（後者以 <see cref="EditableCalendarEvent.RecurrenceEditable"/> 區分）。</summary>
    public CalendarRecurrenceRule? Recurrence { get; init; }

    /// <summary>全天的事件。</summary>
    public bool IsAllDay => Start.Kind == CalendarTimeKind.Date;
}

/// <summary>事件可以編輯的欄位（比較看到的值、改成的值與伺服器的值的單位）；已分歧的寫入以它列出衝突的欄位。</summary>
public enum CalendarEditableField
{
    Summary,
    Location,
    Description,

    /// <summary>開始、結束、全天與時區一起。</summary>
    Time,

    /// <summary>顯示為忙碌或空閒。</summary>
    Transparency,
    Guests,
    Alarms,
    Recurrence,
}

/// <summary>一個要編輯的事件（或重複事件的某一次）：看到的值與可以做的事。</summary>
public sealed record EditableCalendarEvent
{
    /// <summary>資源。</summary>
    public required CalendarResourceId Resource { get; init; }

    /// <summary>所在的行事曆。</summary>
    public required CalendarId Calendar { get; init; }

    /// <summary>事件的 <c>UID</c>。</summary>
    public required string Uid { get; init; }

    /// <summary>目標：重複事件的那一次（<c>RECURRENCE-ID</c> 的形式）；不重複的事件為 <see langword="null"/>。</summary>
    public CalendarTime? Occurrence { get; init; }

    /// <summary>我的角色。</summary>
    public required CalendarEventRole Role { get; init; }

    /// <summary>事件屬於重複的系列。</summary>
    public bool IsRecurring { get; init; }

    /// <summary>目標已有例外（那一次的內容或時間與系列不同）。</summary>
    public bool IsException { get; init; }

    /// <summary>目標是系列的第一次發生（沒有「這一次及之後」）。</summary>
    public bool IsFirstOccurrence { get; init; }

    /// <summary>目標的欄位值（看到的值）：例外時是例外的值，否則是系列的值，時間是那一次的開始與結束。</summary>
    public required CalendarEventFields Fields { get; init; }

    /// <summary>重複規則可以編輯；否則以 <see cref="RecurrenceText"/> 唯讀顯示並逐字保留。</summary>
    public bool RecurrenceEditable { get; init; }

    /// <summary>規則不能表示時，原文的規則（<c>RRULE</c> 的值，多個規則以換行分隔；有 <c>RDATE</c> 時另加說明由介面決定）；其他情形為 <see langword="null"/>。</summary>
    public string? RecurrenceText { get; init; }

    /// <summary>提醒可以編輯；否則唯讀顯示並逐字保留。</summary>
    public bool AlarmsEditable { get; init; }

    /// <summary>可以選「這一次及之後」：主辦人、系列恰好一個規則、目標不是第一次。</summary>
    public bool CanSplit { get; init; }

    /// <summary>以「所有的發生」或「這一次及之後」移動到其他日期是可以的（規則沒有不能輪轉的 <c>BY</c> 部分）。</summary>
    public bool CanMoveSeriesDates { get; init; }

    /// <summary>
    /// 系列有從某一次起另外改過時間的例外（<c>RANGE=THISANDFUTURE</c>）：以「所有的發生」改時間（移動或改長度，不論日期是否改變）不可以，
    /// 整個系列一起移動時那些發生不會跟著移動；以「這一次及之後」做任何修改也不可以，分割會讓範圍中的發生回到原本的時間。
    /// 「這一次及之後」的刪除不受影響。
    /// </summary>
    public bool SeriesTimesLocked { get; init; }

    /// <summary>
    /// 這一次是從某一次起另外改過時間的起點（帶 <c>RANGE=THISANDFUTURE</c> 的例外本身）：以「只有這一次」修改（任何欄位）或刪除都不可以，
    /// 兩者都會改到之後的發生。
    /// </summary>
    public bool ThisOccurrenceLocked { get; init; }

    /// <summary>提醒的數量上限。</summary>
    public int MaxAlarms { get; init; } = 5;

    /// <summary>伺服器代寄邀請（有來賓時 MailDesk 不寄）。</summary>
    public bool ServerSendsInvitations { get; init; }

    /// <summary>資源有尚未同步的修改。</summary>
    public bool HasUnsyncedChange { get; init; }
}

/// <summary>建立、修改或刪除事件的結果。</summary>
public enum CalendarEditOutcome
{
    /// <summary>已更新本機的顯示並排入待送出。</summary>
    Queued,

    /// <summary>看到的值與改成的值相同，沒有任何改變。</summary>
    NoChange,

    /// <summary>帳號沒有開啟行事曆同步。</summary>
    NotSyncing,

    /// <summary>行事曆不存在、不是自己的或唯讀。</summary>
    CalendarNotWritable,

    /// <summary>我的角色不允許這個修改（例如來賓改時間或標題）。</summary>
    NotAllowed,

    /// <summary>事件或那一次發生已不存在（或在本機已有不同的內容：看到的值已不是目前的值）。</summary>
    EventNotFound,

    /// <summary>欄位不合規格（結束早於開始、位址無效、提醒太多、時區不存在等）。</summary>
    InvalidFields,

    /// <summary>這個範圍不能用於這個修改（例如規則不能整體移到其他日期、來賓的「這一次及之後」）。</summary>
    ScopeNotAvailable,

    /// <summary>原文無法安全地修改：沒有寫入，意圖直接列入需要處理。</summary>
    UnsafeContent,
}

/// <summary>建立、修改或刪除事件的結果。</summary>
/// <param name="Outcome">結果。</param>
/// <param name="Change">排入或列入需要處理的意圖；沒有建立時為 <see langword="null"/>。</param>
/// <param name="Resource">本機顯示改變的資源（建立時是新的資源；分割時是原系列）；沒有時為 <see langword="null"/>。</param>
public sealed record CalendarEventEditResult(CalendarEditOutcome Outcome, CalendarChangeId? Change = null, CalendarResourceId? Resource = null)
{
    /// <summary>加入復原堆疊的項目，短暫通知的「復原」以它指稱；沒有加入時為 <see langword="null"/>。</summary>
    public long? UndoEntry { get; init; }
}

/// <summary>建立事件的要求。</summary>
/// <param name="Calendar">行事曆（必須是自己的、可寫入的）。</param>
/// <param name="Fields">欄位；來賓的回覆狀態忽略（新來賓一律是尚未回覆）。</param>
public sealed record CalendarCreateRequest(CalendarId Calendar, CalendarEventFields Fields);

/// <summary>修改事件的要求。</summary>
/// <param name="Resource">資源。</param>
/// <param name="Occurrence">目標：重複事件的那一次；不重複時為 <see langword="null"/>。</param>
/// <param name="Scope">範圍；不重複的事件一律是所有的發生。</param>
/// <param name="Seen">看到的值（<see cref="EditableCalendarEvent.Fields"/>）。</param>
/// <param name="Changed">改成的值。</param>
public sealed record CalendarUpdateRequest(
    CalendarResourceId Resource,
    CalendarTime? Occurrence,
    CalendarEditScope Scope,
    CalendarEventFields Seen,
    CalendarEventFields Changed);

/// <summary>刪除事件的要求。</summary>
/// <param name="Resource">資源。</param>
/// <param name="Occurrence">目標；不重複時為 <see langword="null"/>。</param>
/// <param name="Scope">範圍；來賓只能刪除整個事件。</param>
/// <param name="Seen">看到的值：伺服器上的事件在這之後被其他地方修改時不刪除，列入需要處理。</param>
public sealed record CalendarDeleteRequest(CalendarResourceId Resource, CalendarTime? Occurrence, CalendarEditScope Scope, CalendarEventFields Seen);

/// <summary>
/// 事件的建立、修改與刪除：檢查之後在一個交易中更新本機的顯示並新增意圖，再叫醒帳號的同步送出；成功排入時加入行事曆的復原堆疊。
/// 只寫入自己的、可寫入的行事曆；寫入前比較看到的值與伺服器的值，不靜默覆寫他人的修改。可以從任何執行緒呼叫。
/// </summary>
public interface ICalendarEditing
{
    /// <summary>
    /// 要編輯的事件：<paramref name="occurrence"/> 是重複事件的那一次（<see cref="CalendarOccurrence.RecurrenceId"/>），不重複時為 <see langword="null"/>。
    /// 資源或那一次不存在、或無法解讀時為 <see langword="null"/>。
    /// </summary>
    Task<EditableCalendarEvent?> LoadAsync(CalendarResourceId resource, CalendarTime? occurrence, CancellationToken cancellationToken = default);

    /// <summary>可以建立事件的行事曆（所有開啟同步的帳號中自己的、可寫入的），依帳號與行事曆的排列。</summary>
    Task<IReadOnlyList<CalendarInfo>> GetWritableCalendarsAsync(CancellationToken cancellationToken = default);

    /// <summary>新事件預設的行事曆：上次成功建立事件的那一個（仍可寫入時），否則第一個可寫入的；都沒有時為 <see langword="null"/>。</summary>
    Task<CalendarId?> GetDefaultCalendarAsync(CancellationToken cancellationToken = default);

    /// <summary>建立事件。</summary>
    Task<CalendarEventEditResult> CreateAsync(CalendarCreateRequest request, CancellationToken cancellationToken = default);

    /// <summary>修改事件（包括移動與調整長度）。</summary>
    Task<CalendarEventEditResult> UpdateAsync(CalendarUpdateRequest request, CancellationToken cancellationToken = default);

    /// <summary>刪除事件、那一次或那一次及之後。</summary>
    Task<CalendarEventEditResult> DeleteAsync(CalendarDeleteRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// 已分歧而列入需要處理的修改，改為以我的修改覆寫：改變的欄位寫成改成的值，沒有改變的欄位仍保留伺服器的值。
    /// 意圖不存在或不是已分歧時不做任何事。
    /// </summary>
    Task OverwriteAsync(CalendarChangeId change, CancellationToken cancellationToken = default);
}

/// <summary>
/// 行事曆的復原與重做：在記憶體中，只屬於行事曆，最多 50 個項目，重新啟動後是空的；新的動作清空重做。
/// 復原以完整的快照寫回（伺服器的內容已被其他地方修改時不覆寫，列入需要處理）。可以從任何執行緒呼叫。
/// </summary>
public interface ICalendarUndo
{
    /// <summary>有可以復原的項目。</summary>
    bool CanUndo { get; }

    /// <summary>有可以重做的項目。</summary>
    bool CanRedo { get; }

    /// <summary>堆疊改變時引發，在改變堆疊的那個執行緒上。</summary>
    event EventHandler? Changed;

    /// <summary>
    /// 復原 <paramref name="entry"/>（短暫通知的「復原」），或 <see langword="null"/> 時復原最上面的項目。
    /// 項目已不在堆疊中時傳回 <see langword="null"/>。
    /// </summary>
    Task<CalendarEventEditResult?> UndoAsync(long? entry = null, CancellationToken cancellationToken = default);

    /// <summary>重做最上面的項目；沒有時傳回 <see langword="null"/>。</summary>
    Task<CalendarEventEditResult?> RedoAsync(CancellationToken cancellationToken = default);
}

/// <summary>時區選擇器的一個時區。</summary>
/// <param name="Id">時區資料庫的名稱（IANA）。</param>
/// <param name="DisplayName">在地化的名稱（有 Windows 對照時是 Windows 以介面語言提供的顯示名稱，否則是 <paramref name="Id"/>）。</param>
/// <param name="Offset">在查詢的時刻與 UTC 的位移。</param>
public sealed record CalendarTimeZoneInfo(string Id, string DisplayName, TimeSpan Offset);

/// <summary>事件編輯用的時區：完整的時區清單，以及牆上時間與確切時刻的換算（與行事曆的時區層相同的規則）。</summary>
public interface ICalendarTimeZones
{
    /// <summary>Windows 的本機時區對應的 IANA 名稱；無法對應時是 <c>UTC</c>。</summary>
    string LocalZoneId { get; }

    /// <summary>時區資料庫的所有正式名稱，依在 <paramref name="at"/> 的位移、再依名稱排序。</summary>
    IReadOnlyList<CalendarTimeZoneInfo> GetZones(DateTimeOffset at);

    /// <summary>一個時區在 <paramref name="at"/> 的資訊；名稱不是資料庫中的時區時為 <see langword="null"/>。</summary>
    CalendarTimeZoneInfo? Find(string id, DateTimeOffset at);

    /// <summary>
    /// 時區中的牆上時間換成確切的時刻（位移是那個時刻的位移）：不存在的牆上時間往後移到存在的時間，重複的取較早的那一次。
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="zoneId"/> 不是資料庫中的時區。</exception>
    DateTimeOffset ToInstant(DateTime wall, string zoneId);

    /// <summary>確切的時刻在時區中的牆上時間。</summary>
    /// <exception cref="ArgumentException"><paramref name="zoneId"/> 不是資料庫中的時區。</exception>
    DateTime ToWall(DateTimeOffset instant, string zoneId);
}
