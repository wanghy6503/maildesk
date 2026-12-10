using System.Globalization;
using System.Text;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.E2E.Tests.Harness;
using MailDesk.Infrastructure.Calendar.Expansion;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.E2E.Tests.Calendar;

/// <summary>
/// 在設定檔目錄中以產品的行事曆儲存建立同步下來的行事曆：合成信箱的帳號開啟行事曆同步（服務位址是本機回送位址上不存在的埠，
/// 而且帳號沒有連線設定與密碼，所以同步不會連線到任何地方），兩個行事曆與以今天為準的事件。事件是浮動時間（以本機時區顯示）。
/// </summary>
internal static class CalendarSeed
{
    public const string WorkCalendar = "工作";
    public const string TeamCalendar = "團隊";
    public const string DesignReview = "設計審查";
    public const string Budget = "預算會議";
    public const string WeeklySync = "專案週會";
    public const string Holiday = "年終假期";
    public const string Maintenance = "伺服器維護";

    /// <summary>今天 16:00 到 17:00 的個人事件（沒有主辦人與來賓）：我是主辦人，可以拖曳與以鍵盤移動。</summary>
    public const string FocusTime = "專注時間";

    public static void Create(string profileDirectory)
    {
        SyntheticMailbox.Create(profileDirectory, messageCount: 30);
        ProfileLayout layout = ProfileLayout.Resolve(profileDirectory);
        var connections = new StorageConnectionFactory(layout.DatabaseFile);
        using (var writer = new StorageWriter(connections, [], TimeProvider.System, NullLogger<StorageWriter>.Instance))
        using (var reader = new StorageReader(connections))
        {
            var store = new CalendarStore(writer, reader, new CalendarSeriesSpans(), TimeProvider.System, NullLogger<CalendarStore>.Instance);
            var account = new AccountId(AccountIdOf(layout.DatabaseFile));
            var settings = new CalendarAccountSettings(true, new Uri("https://127.0.0.1:9/dav/"), null);
            Assert.True(store.EnableAsync(account, settings, [Listed("work", WorkCalendar, "#C02A5B", CalendarOwnership.Mine), Listed("team", TeamCalendar, null, CalendarOwnership.Others)]).GetAwaiter().GetResult());
            IReadOnlyList<StoredCalendar> calendars = store.GetCalendarsAsync(account).GetAwaiter().GetResult();
            StoredCalendar work = calendars.Single(calendar => calendar.Name == WorkCalendar);
            StoredCalendar team = calendars.Single(calendar => calendar.Name == TeamCalendar);

            DateTime today = DateTime.Today;
            DateTime monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            store.WriteServerResourcesAsync(work.Id, account,
            [
                Resource(work, 1, Event("design-review", DesignReview, today.AddHours(10), today.AddHours(11), location: "3 樓會議室 https://meet.example.com/design", description: "議程：https://docs.example.org/agenda")),
                Resource(work, 2, Event("budget", Budget, today.AddHours(10.5), today.AddHours(12))),
                Resource(work, 3, Event("weekly", WeeklySync, monday.AddDays(-14).AddHours(9), monday.AddDays(-14).AddHours(10), rule: "FREQ=WEEKLY;BYDAY=MO")),
                Resource(work, 4, AllDay("holiday", Holiday, DateOnly.FromDateTime(today.AddDays(1)), 2)),
                Resource(work, 5, Event("focus", FocusTime, today.AddHours(16), today.AddHours(17), personal: true)),
            ]).GetAwaiter().GetResult();
            store.WriteServerResourcesAsync(team.Id, account,
            [
                Resource(team, 1, Event("maintenance", Maintenance, today.AddHours(14), today.AddHours(15))),
            ]).GetAwaiter().GetResult();
        }

        SqliteConnection.ClearAllPools();
    }

    private static long AccountIdOf(string databaseFile)
    {
        using var connection = new SqliteConnection($"Data Source={databaseFile}");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM account ORDER BY id LIMIT 1";
        return (long)command.ExecuteScalar()!;
    }

    private static ListedCalendar Listed(string path, string name, string? color, CalendarOwnership ownership) => new(
        new Uri($"https://127.0.0.1:9/dav/calendars/me/{path}/"),
        name,
        string.Empty,
        color,
        ownership != CalendarOwnership.Mine,
        ownership,
        ["mailto:" + SyntheticMailbox.AccountAddress],
        null,
        CalendarCapabilities.Unknown(canWrite: ownership == CalendarOwnership.Mine),
        SupportsSyncReport: true);

    private static ServerResource Resource(StoredCalendar calendar, int index, string text) =>
        new(new Uri(calendar.Href, $"{index}.ics"), $"\"{index}\"", text);

    private static string Event(string uid, string summary, DateTime start, DateTime end, string? location = null, string? description = null, string? rule = null, bool personal = false)
    {
        if (personal)
        {
            return "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//MailDesk//E2E//ZH\r\nBEGIN:VEVENT\r\n"
                + $"UID:{uid}@example.com\r\nDTSTAMP:20261201T000000Z\r\n"
                + string.Create(CultureInfo.InvariantCulture, $"DTSTART:{start:yyyyMMdd'T'HHmmss}\r\nDTEND:{end:yyyyMMdd'T'HHmmss}\r\n")
                + $"SUMMARY:{summary}\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
        }

        var text = new StringBuilder();
        text.Append("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//MailDesk//E2E//ZH\r\nBEGIN:VEVENT\r\n");
        text.Append(CultureInfo.InvariantCulture, $"UID:{uid}@example.com\r\nDTSTAMP:20261201T000000Z\r\n");
        text.Append(CultureInfo.InvariantCulture, $"DTSTART:{start:yyyyMMdd'T'HHmmss}\r\nDTEND:{end:yyyyMMdd'T'HHmmss}\r\n");
        text.Append(CultureInfo.InvariantCulture, $"SUMMARY:{summary}\r\n");
        if (location is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $"LOCATION:{location}\r\n");
        }

        if (description is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $"DESCRIPTION:{description}\r\n");
        }

        if (rule is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $"RRULE:{rule}\r\n");
        }

        text.Append("ORGANIZER;CN=Lin Mei:mailto:lin@example.com\r\n");
        text.Append(CultureInfo.InvariantCulture, $"ATTENDEE;CN=Me;PARTSTAT=ACCEPTED:mailto:{SyntheticMailbox.AccountAddress}\r\n");
        text.Append("ATTENDEE;CN=Alice Chen;PARTSTAT=TENTATIVE:mailto:alice@example.com\r\n");
        text.Append("END:VEVENT\r\nEND:VCALENDAR\r\n");
        return text.ToString();
    }

    private static string AllDay(string uid, string summary, DateOnly day, int days) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//MailDesk//E2E//ZH\r\nBEGIN:VEVENT\r\n"
        + $"UID:{uid}@example.com\r\nDTSTAMP:20261201T000000Z\r\n"
        + string.Create(CultureInfo.InvariantCulture, $"DTSTART;VALUE=DATE:{day:yyyyMMdd}\r\nDTEND;VALUE=DATE:{day.AddDays(days):yyyyMMdd}\r\n")
        + $"SUMMARY:{summary}\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
}
