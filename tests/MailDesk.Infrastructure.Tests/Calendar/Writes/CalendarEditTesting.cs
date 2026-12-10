using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Tests.Calendar.Sync;

namespace MailDesk.Infrastructure.Tests.Calendar.Writes;

/// <summary>事件編輯的服務測試共用的原文（虛構，位址只用 example.com、example.org）與替身。</summary>
internal static class CalendarEditTesting
{
    /// <summary>
    /// 一個沒有主辦人的個人事件（我是主辦人）：2026-12-10 09:00 到 10:00（UTC），地點與一行未知的屬性（另一個用戶端寫入的）。
    /// </summary>
    public static string Personal(string uid, string summary, string location = "Room 1", string start = "20261210T090000Z", string end = "20261210T100000Z", string extra = "") =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Other//Client//EN\r\nBEGIN:VEVENT\r\nUID:" + uid
        + "\r\nDTSTAMP:20261201T000000Z\r\nSEQUENCE:0\r\nDTSTART:" + start + "\r\nDTEND:" + end + "\r\nSUMMARY:" + summary
        + "\r\nLOCATION:" + location + "\r\nX-OTHER-CLIENT;KEEP=yes:keep me\r\n" + extra
        + "END:VEVENT\r\nEND:VCALENDAR\r\n";

    /// <summary>每週一 09:00（UTC）的系列，從 2026-12-07 起共 4 次，沒有主辦人（我是主辦人）。</summary>
    public static string Weekly(string uid, string summary, string extra = "") =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Other//Client//EN\r\nBEGIN:VEVENT\r\nUID:" + uid
        + "\r\nDTSTAMP:20261201T000000Z\r\nSEQUENCE:0\r\nDTSTART:20261207T090000Z\r\nDTEND:20261207T100000Z\r\nRRULE:FREQ=WEEKLY;COUNT=4\r\nSUMMARY:" + summary
        + "\r\n" + extra + "END:VEVENT\r\nEND:VCALENDAR\r\n";

    /// <summary>系列中一次發生的識別（UTC 的時刻）。</summary>
    public static CalendarTime At(string value) => CalendarTime.At(DateTimeOffset.Parse(value, CultureInfo.InvariantCulture));

    /// <summary>新事件的欄位：2026-12-11 14:00 到 15:00（台北），開始前 10 分鐘提醒。</summary>
    public static CalendarEventFields NewFields(string summary) => new()
    {
        Summary = summary,
        Location = "Room 9",
        Start = CalendarTime.At(new DateTimeOffset(2026, 12, 11, 14, 0, 0, TimeSpan.FromHours(8))),
        End = CalendarTime.At(new DateTimeOffset(2026, 12, 11, 15, 0, 0, TimeSpan.FromHours(8))),
        TimeZone = "Asia/Taipei",
        Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-10))],
    };

    /// <summary>展開摺行之後，原文中屬性名稱以 <paramref name="name"/> 開頭的行。</summary>
    public static IReadOnlyList<string> Lines(string text, string name) =>
        [.. Regex.Replace(text, "\r\n[ \t]", string.Empty).Split("\r\n").Where(line => line.StartsWith(name, StringComparison.OrdinalIgnoreCase))];

    /// <summary>原文中第一個 <c>SEQUENCE</c> 的值；沒有時是 0。</summary>
    public static int Sequence(string text) =>
        Lines(text, "SEQUENCE:") is [var line, ..] ? int.Parse(line["SEQUENCE:".Length..], CultureInfo.InvariantCulture) : 0;

    /// <summary>伺服器上一個資源的內容。</summary>
    public static string Content(FakeCalendar calendar, string name) => calendar.Resources[name].Content;

    /// <summary>伺服器上唯一的資源的名稱。</summary>
    public static string OnlyName(FakeCalendar calendar) => Assert.Single(calendar.Resources.Keys);
}

/// <summary>記錄每次呼叫的邀請規劃者：有其他與會者時對他們寄一封邀請（方法依種類）。</summary>
internal sealed class RecordingPlanner : ICalendarInvitationPlanner
{
    private readonly ConcurrentQueue<CalendarInvitationInput> _inputs = new();

    public IReadOnlyList<CalendarInvitationInput> Inputs => [.. _inputs];

    public IReadOnlyList<CalendarInvitationPlan> Plan(CalendarInvitationInput input)
    {
        _inputs.Enqueue(input);
        return
        [
            new CalendarInvitationPlan(
                input.After is null ? CalendarInvitationMethod.Cancel : CalendarInvitationMethod.Request,
                ["guest@example.org"],
                input.After ?? input.Before ?? "BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n",
                "Subject",
                "Summary"),
        ];
    }
}

/// <summary>讀出事件、建立修改與刪除的要求。</summary>
internal static class CalendarEditRequests
{
    public static async Task<EditableCalendarEvent> LoadAsync(CalendarFixture fixture, CalendarResourceId resource, CalendarTime? occurrence = null) =>
        await fixture.Editing.LoadAsync(resource, occurrence, TestContext.Current.CancellationToken) ?? throw new InvalidOperationException("The event was not loaded.");

    public static CalendarUpdateRequest Update(EditableCalendarEvent target, Func<CalendarEventFields, CalendarEventFields> change, CalendarEditScope scope = CalendarEditScope.AllOccurrences) =>
        new(target.Resource, target.Occurrence, scope, target.Fields, change(target.Fields));

    public static CalendarDeleteRequest Delete(EditableCalendarEvent target, CalendarEditScope scope = CalendarEditScope.AllOccurrences) =>
        new(target.Resource, target.Occurrence, scope, target.Fields);

    /// <summary>資源的識別碼（以網址的最後一段找）。</summary>
    public static CalendarResourceId Resource(CalendarFixture fixture, string name) =>
        new(fixture.Scalar<long>("SELECT id FROM calendar_resource WHERE href LIKE @Pattern", new { Pattern = "%/" + name }));

    /// <summary>引擎欄位的顯示：讀出時的值。</summary>
    public static IReadOnlyList<CalendarFieldKind> Kinds(params CalendarFieldKind[] kinds) => kinds;
}
