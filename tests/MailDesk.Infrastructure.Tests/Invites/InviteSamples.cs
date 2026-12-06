namespace MailDesk.Infrastructure.Tests.Invites;

/// <summary>自撰的樣本行事曆檔（不是真實的邀請）：位址只用 example.com、example.org、example.net。</summary>
internal static class InviteSamples
{
    /// <summary>測試的本機時區：固定的 UTC+8，不受執行測試的電腦影響。</summary>
    public static readonly TimeZoneInfo Taipei = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");

    /// <summary>美東時間的 VTIMEZONE，以 Outlook 慣用的顯示名稱作為 TZID（時區資料庫不認得它）。</summary>
    public const string EasternZone =
        """
        BEGIN:VTIMEZONE
        TZID:(UTC-05:00) Eastern Time (US & Canada)
        BEGIN:STANDARD
        DTSTART:16011104T020000
        RRULE:FREQ=YEARLY;BYDAY=1SU;BYMONTH=11
        TZOFFSETFROM:-0400
        TZOFFSETTO:-0500
        END:STANDARD
        BEGIN:DAYLIGHT
        DTSTART:16010311T020000
        RRULE:FREQ=YEARLY;BYDAY=2SU;BYMONTH=3
        TZOFFSETFROM:-0500
        TZOFFSETTO:-0400
        END:DAYLIGHT
        END:VTIMEZONE
        """;

    /// <summary>以方法、VTIMEZONE 與元件組成一份行事曆檔（CRLF 換行）。</summary>
    public static string Calendar(string? method, params string[] components)
    {
        string header = method is null ? string.Empty : $"METHOD:{method}\n";
        string body = string.Join("\n", components);
        return $"BEGIN:VCALENDAR\nVERSION:2.0\nPRODID:-//Example Corp//Calendar//EN\n{header}{body}\nEND:VCALENDAR\n".ReplaceLineEndings("\r\n");
    }

    /// <summary>
    /// 一個事件：<paramref name="lines"/> 是 UID 以外的屬性。預設的主辦人是 organizer@example.org，與會者是 me@example.com 與 bob@example.net。
    /// </summary>
    public static string Event(string uid = "meeting-1@example.org", int sequence = 0, string stamp = "20261201T010000Z", params string[] lines)
    {
        IEnumerable<string> properties = lines.Length > 0 ? lines : DefaultLines;
        return string.Join(
            "\n",
            [
                "BEGIN:VEVENT",
                $"UID:{uid}",
                $"SEQUENCE:{sequence}",
                $"DTSTAMP:{stamp}",
                .. properties,
                "END:VEVENT",
            ]);
    }

    /// <summary>預設的事件內容：台北時間 2026-12-10 09:00–10:00 的週會。</summary>
    public static readonly string[] DefaultLines =
    [
        "DTSTART;TZID=Asia/Taipei:20261210T090000",
        "DTEND;TZID=Asia/Taipei:20261210T100000",
        "SUMMARY:產品週會",
        "LOCATION:3 樓會議室",
        "ORGANIZER;CN=王主辦:mailto:organizer@example.org",
        "ATTENDEE;CN=林雨晴;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:me@example.com",
        "ATTENDEE;CN=Bob;PARTSTAT=ACCEPTED:mailto:bob@example.net",
    ];

    /// <summary>預設內容的邀請（REQUEST）。</summary>
    public static string Request(string uid = "meeting-1@example.org", int sequence = 0, string stamp = "20261201T010000Z") =>
        Calendar("REQUEST", Event(uid, sequence, stamp));
}
