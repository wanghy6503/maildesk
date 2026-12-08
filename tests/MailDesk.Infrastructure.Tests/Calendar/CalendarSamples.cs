using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Tests.Calendar;

/// <summary>自撰的行事曆檔樣本（不是真實的資料）：位址只用 example.com、example.org、example.net。</summary>
internal static class CalendarSamples
{
    /// <summary>
    /// 美東的規則，以 Outlook 慣用的顯示名稱作為 TZID（時區資料庫不認得它）：11 月第一個星期日 02:00 回到標準時間、3 月第二個星期日 02:00 開始日光節約。
    /// </summary>
    public static readonly string[] OutlookEastern =
    [
        "BEGIN:VTIMEZONE",
        "TZID:(UTC-05:00) Eastern Time (US & Canada)",
        "BEGIN:STANDARD",
        "DTSTART:16011104T020000",
        "RRULE:FREQ=YEARLY;BYDAY=1SU;BYMONTH=11",
        "TZOFFSETFROM:-0400",
        "TZOFFSETTO:-0500",
        "END:STANDARD",
        "BEGIN:DAYLIGHT",
        "DTSTART:16010311T020000",
        "RRULE:FREQ=YEARLY;BYDAY=2SU;BYMONTH=3",
        "TZOFFSETFROM:-0500",
        "TZOFFSETTO:-0400",
        "END:DAYLIGHT",
        "END:VTIMEZONE",
    ];

    /// <summary>Outlook 為沒有日光節約時間的時區寫的定義：兩個觀測的位移相同。</summary>
    public static readonly string[] OutlookTaipei =
    [
        "BEGIN:VTIMEZONE",
        "TZID:(UTC+08:00) Taipei",
        "BEGIN:STANDARD",
        "DTSTART:16010101T000000",
        "TZOFFSETFROM:+0800",
        "TZOFFSETTO:+0800",
        "END:STANDARD",
        "BEGIN:DAYLIGHT",
        "DTSTART:16010101T000000",
        "TZOFFSETFROM:+0800",
        "TZOFFSETTO:+0800",
        "END:DAYLIGHT",
        "END:VTIMEZONE",
    ];

    /// <summary>
    /// 「Customized Time Zone」的南半球規則：4 月第一個星期日 03:00 回到 +10:00、10 月第一個星期日 02:00 開始 +11:00。
    /// </summary>
    public static readonly string[] CustomizedSouthern =
    [
        "BEGIN:VTIMEZONE",
        "TZID:Customized Time Zone",
        "BEGIN:STANDARD",
        "DTSTART:16010401T030000",
        "RRULE:FREQ=YEARLY;BYDAY=1SU;BYMONTH=4",
        "TZOFFSETFROM:+1100",
        "TZOFFSETTO:+1000",
        "TZNAME:Custom Standard",
        "END:STANDARD",
        "BEGIN:DAYLIGHT",
        "DTSTART:16011001T020000",
        "RRULE:FREQ=YEARLY;BYDAY=1SU;BYMONTH=10",
        "TZOFFSETFROM:+1000",
        "TZOFFSETTO:+1100",
        "TZNAME:Custom Daylight",
        "END:DAYLIGHT",
        "END:VTIMEZONE",
    ];

    /// <summary>
    /// 過期的墨西哥市定義：墨西哥在 2022 年 10 月廢除日光節約時間，但這個定義仍有 4 月第一個星期日到 10 月最後一個星期日的 -05:00。
    /// </summary>
    public static readonly string[] StaleMexicoCity =
    [
        "BEGIN:VTIMEZONE",
        "TZID:America/Mexico_City",
        "BEGIN:DAYLIGHT",
        "TZOFFSETFROM:-0600",
        "TZOFFSETTO:-0500",
        "DTSTART:19700405T020000",
        "RRULE:FREQ=YEARLY;BYMONTH=4;BYDAY=1SU",
        "END:DAYLIGHT",
        "BEGIN:STANDARD",
        "TZOFFSETFROM:-0500",
        "TZOFFSETTO:-0600",
        "DTSTART:19701025T020000",
        "RRULE:FREQ=YEARLY;BYMONTH=10;BYDAY=-1SU",
        "END:STANDARD",
        "END:VTIMEZONE",
    ];

    /// <summary>以元件的行組成一份行事曆檔（CRLF 換行）。</summary>
    public static string Text(params string[] lines) =>
        string.Join("\r\n", ["BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Example Corp//Calendar//EN", .. lines, "END:VCALENDAR"]) + "\r\n";

    /// <summary>以元件的行組成並載入一份行事曆檔。</summary>
    public static IcalCalendar Load(params string[] lines) =>
        IcalCalendar.Load(Text(lines)) ?? throw new InvalidOperationException("The sample did not load.");

    /// <summary>一個事件的行：UID 與時間戳記之外是 <paramref name="lines"/>。</summary>
    public static string[] Event(string uid, params string[] lines) =>
        ["BEGIN:VEVENT", $"UID:{uid}", "DTSTAMP:20261201T010000Z", .. lines, "END:VEVENT"];
}
