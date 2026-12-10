namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>編輯引擎的測試的樣本（自撰，不是真實的資料）：位址只用 example.com、example.org、example.net。</summary>
internal static class EditingSamples
{
    public const string WeeklyUid = "weekly@example.org";

    /// <summary>美東的定義（以每年的規則寫成）。</summary>
    public static readonly string[] NewYork =
    [
        "BEGIN:VTIMEZONE",
        "TZID:America/New_York",
        "BEGIN:DAYLIGHT",
        "TZOFFSETFROM:-0500",
        "TZOFFSETTO:-0400",
        "TZNAME:EDT",
        "DTSTART:19700308T020000",
        "RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=2SU",
        "END:DAYLIGHT",
        "BEGIN:STANDARD",
        "TZOFFSETFROM:-0400",
        "TZOFFSETTO:-0500",
        "TZNAME:EST",
        "DTSTART:19701101T020000",
        "RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=1SU",
        "END:STANDARD",
        "END:VTIMEZONE",
    ];

    /// <summary>伺服器上常見而程式庫無法照原樣寫出、介面也不能表示的內容：都必須逐字保留。</summary>
    public static readonly string[] Unusual =
    [
        "ATTENDEE;CN=Room 1;CUTYPE=ROOM;PARTSTAT=ACCEPTED:urn:x-uid:room-1",
        "ATTENDEE;CN=Principal;PARTSTAT=NEEDS-ACTION:https://example.com/principals/users/someone/",
        "X-UNKNOWN;x-lower=value:keep me",
        "PRIORITY:not a number",
    ];

    /// <summary>主辦人是我、來賓是 Bob 的與會者行。</summary>
    public static readonly string[] Meeting =
    [
        "ORGANIZER;CN=Me:mailto:me@example.com",
        "ATTENDEE;CN=Me;ROLE=CHAIR;PARTSTAT=ACCEPTED:mailto:me@example.com",
        "ATTENDEE;CN=Bob;ROLE=REQ-PARTICIPANT;PARTSTAT=ACCEPTED:mailto:bob@example.net",
    ];

    public const string FoldedSummary = "SUMMARY;LANGUAGE=en:Weekly sync with a summary that is long enough to have been folded by \r\n the server";

    public const string TenMinutes = "TRIGGER:-PT10M";

    /// <summary>
    /// 美東每週一上午 9 點的系列（2026 年 10 月 5 日起，11 月 1 日結束日光節約時間），排除 10 月 12 日；
    /// 10 月 19 日的例外移到 11 點並有自己的標題；11 月 2 日的例外沒有移動、只改了地點。另有其他 <c>UID</c> 的事件。
    /// </summary>
    public static string Weekly(string rule = "RRULE:FREQ=WEEKLY;BYDAY=MO;UNTIL=20261231T235959Z", params string[] extra) => EditingTesting.Text(
    [
        "X-WR-CALNAME;x-Lower-Case=Mixed:Work",
        .. NewYork,
        "BEGIN:VEVENT",
        "UID:" + WeeklyUid,
        "DTSTAMP:20261201T010000Z",
        "SEQUENCE:2",
        "DTSTART;TZID=America/New_York:20261005T090000",
        "DTEND;TZID=America/New_York:20261005T100000",
        rule,
        "EXDATE;TZID=America/New_York:20261012T090000",
        FoldedSummary,
        "LOCATION:Room 1",
        "DESCRIPTION:Agenda\\nItem one\\, item two",
        "TRANSP:OPAQUE",
        .. Meeting,
        .. Unusual,
        .. extra,
        "BEGIN:VALARM",
        "ACTION:DISPLAY",
        "DESCRIPTION:Reminder",
        TenMinutes,
        "END:VALARM",
        "END:VEVENT",
        "BEGIN:VEVENT",
        "UID:" + WeeklyUid,
        "DTSTAMP:20261201T010000Z",
        "SEQUENCE:2",
        "RECURRENCE-ID;TZID=America/New_York:20261019T090000",
        "DTSTART;TZID=America/New_York:20261019T110000",
        "DTEND;TZID=America/New_York:20261019T120000",
        "SUMMARY:Moved sync",
        "LOCATION:Room 1",
        "DESCRIPTION:Agenda\\nItem one\\, item two",
        .. Meeting,
        "END:VEVENT",
        "BEGIN:VEVENT",
        "UID:" + WeeklyUid,
        "DTSTAMP:20261201T010000Z",
        "SEQUENCE:2",
        "RECURRENCE-ID;TZID=America/New_York:20261102T090000",
        "DTSTART;TZID=America/New_York:20261102T090000",
        "DTEND;TZID=America/New_York:20261102T100000",
        FoldedSummary,
        "LOCATION:Room 2",
        "DESCRIPTION:Agenda\\nItem one\\, item two",
        .. Meeting,
        "END:VEVENT",
        .. EditingTesting.Event("other@example.org", "DTSTART:20261210T010000Z", "SUMMARY:Other"),
    ]);

    /// <summary>不重複的計時事件（台北），我是主辦人、沒有來賓。</summary>
    public static string Single(params string[] lines) => EditingTesting.Text(
    [
        .. EditingTesting.Event(
            "single@example.org",
            [
                "DTSTART;TZID=Asia/Taipei:20261215T140000",
                "DTEND;TZID=Asia/Taipei:20261215T150000",
                "SUMMARY:Review",
                .. lines,
            ]),
    ]);
}
