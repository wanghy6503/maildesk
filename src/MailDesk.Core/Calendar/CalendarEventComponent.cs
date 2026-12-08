using MailDesk.Core.Invites;

namespace MailDesk.Core.Calendar;

/// <summary>事件的狀態（<c>STATUS</c>）。</summary>
public enum CalendarEventStatus
{
    /// <summary>確定（<c>CONFIRMED</c>）；檔案沒有寫明或寫了不認得的值時也是這個。</summary>
    Confirmed,

    /// <summary>暫定（<c>TENTATIVE</c>）。</summary>
    Tentative,

    /// <summary>取消（<c>CANCELLED</c>）。</summary>
    Cancelled,
}

/// <summary>事件佔用時間的方式（<c>TRANSP</c>）。</summary>
public enum CalendarTransparency
{
    /// <summary>忙碌（<c>OPAQUE</c>，沒有寫明時的預設）。</summary>
    Busy,

    /// <summary>空閒（<c>TRANSPARENT</c>）。</summary>
    Free,
}

/// <summary>與會者的角色（<c>ROLE</c>）。</summary>
public enum CalendarAttendeeRole
{
    /// <summary>必要的與會者（<c>REQ-PARTICIPANT</c>，沒有寫明或不認得時的預設）。</summary>
    Required,

    /// <summary>選擇性的與會者（<c>OPT-PARTICIPANT</c>）。</summary>
    Optional,

    /// <summary>會議的主持（<c>CHAIR</c>）。</summary>
    Chair,

    /// <summary>只是知會、不參加（<c>NON-PARTICIPANT</c>）。</summary>
    NonParticipant,
}

/// <summary>事件的一位與會者。</summary>
/// <param name="Person">名稱與位址（值不是 <c>mailto:</c> 時位址是空字串）。</param>
/// <param name="Role">角色。</param>
/// <param name="Participation">回覆狀態。</param>
public sealed record CalendarAttendee(InvitePerson Person, CalendarAttendeeRole Role, InviteParticipation Participation);

/// <summary>
/// 行事曆資源中一個 <c>VEVENT</c> 的正規化內容：系列（沒有 <c>RECURRENCE-ID</c>）或系列中某一次的例外。
/// 原文是寫回的唯一來源，這些欄位都由原文計算。
/// </summary>
public sealed record CalendarEventComponent
{
    /// <summary><c>UID</c>。</summary>
    public required string Uid { get; init; }

    /// <summary>
    /// 例外取代的那一次（<c>RECURRENCE-ID</c>）：計時的系列是確切的時刻，全天的系列是日期，浮動的系列是牆上時間；
    /// 系列本身與不重複的事件為 <see langword="null"/>。
    /// </summary>
    public CalendarTime? RecurrenceId { get; init; }

    /// <summary>例外帶有 <c>RANGE=THISANDFUTURE</c>：那一次與之後的發生都套用這個例外。</summary>
    public bool IsThisAndFuture { get; init; }

    /// <summary>開始。</summary>
    public required CalendarTime Start { get; init; }

    /// <summary>
    /// 結束：全天的事件是不含的結束日；沒有 <c>DTEND</c> 時以 <c>DURATION</c> 計算，兩者都沒有時計時的事件等於開始、全天的事件是開始的隔天。
    /// 結束早於開始時以開始（全天的事件是隔天）為準。
    /// </summary>
    public required CalendarTime End { get; init; }

    /// <summary>
    /// 開始的原時區（檔案中 <c>DTSTART</c> 的 <c>TZID</c>，照原樣）；全天、沒有時區或值帶 <c>Z</c> 時為 <see langword="null"/>。
    /// 時區無法辨識而當作浮動時仍保留原來的名稱。
    /// </summary>
    public string? TimeZone { get; init; }

    /// <summary>
    /// 解析後的時區識別碼：IANA 名稱、<c>UTC</c>，或由檔內 <c>VTIMEZONE</c> 建立的時區的合成識別碼；全天與浮動時為 <see langword="null"/>。
    /// </summary>
    public string? ResolvedTimeZone { get; init; }

    /// <summary>標題（<c>SUMMARY</c>）；沒有時是空字串。</summary>
    public string Summary { get; init; } = string.Empty;

    /// <summary>地點（<c>LOCATION</c>）；沒有時是空字串。</summary>
    public string Location { get; init; } = string.Empty;

    /// <summary>描述的純文字（HTML 已去掉標記），有長度上限；沒有時是空字串。</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>狀態。</summary>
    public CalendarEventStatus Status { get; init; }

    /// <summary>忙碌或空閒。</summary>
    public CalendarTransparency Transparency { get; init; }

    /// <summary>主辦人；沒有時為 <see langword="null"/>。</summary>
    public InvitePerson? Organizer { get; init; }

    /// <summary>與會者，依檔案中的順序。</summary>
    public IReadOnlyList<CalendarAttendee> Attendees { get; init; } = [];

    /// <summary>
    /// 我的位址：呼叫端傳入的帳號身分中，第一個出現在與會者裡的那一個（照傳入的寫法）；都不在時為 <see langword="null"/>。
    /// </summary>
    public string? MyAddress { get; init; }

    /// <summary>我的回覆狀態（<see cref="MyAddress"/> 那位與會者的 <c>PARTSTAT</c>）；我不是與會者時為 <see langword="null"/>。</summary>
    public InviteParticipation? MyParticipation { get; init; }

    /// <summary><c>SEQUENCE</c>；沒有時是 0。</summary>
    public int Sequence { get; init; }

    /// <summary>時間戳記（<c>DTSTAMP</c>，UTC）；這個元件沒有寫時為 <see langword="null"/>，不以現在的時間補上。</summary>
    public DateTimeOffset? Stamp { get; init; }

    /// <summary>這個元件本身有重複的規則（<c>RRULE</c> 或 <c>RDATE</c>）；例外通常沒有。</summary>
    public bool IsRecurring { get; init; }
}

/// <summary>資源中同一個 <c>UID</c> 的所有事件元件（系列與它的例外），依檔案中的順序。</summary>
/// <param name="Uid"><c>UID</c>。</param>
/// <param name="Components">事件元件；至少一個。</param>
public sealed record CalendarEventGroup(string Uid, IReadOnlyList<CalendarEventComponent> Components);
