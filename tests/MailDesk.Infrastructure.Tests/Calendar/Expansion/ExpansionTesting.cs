using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Calendar.Expansion;
using NodaTime;

namespace MailDesk.Infrastructure.Tests.Calendar.Expansion;

/// <summary>展開的測試共用的建立方式與讀取方式。</summary>
internal static class ExpansionTesting
{
    public static readonly string[] Me = ["me@example.com"];

    public static readonly DateTimeZone Utc = DateTimeZone.Utc;

    public static DateTimeZone Zone(string id) => DateTimeZoneProviders.Tzdb[id];

    public static DateTimeOffset At(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    public static CalendarWindow Window(string from, string to) => new(At(from), At(to));

    public static CalendarResourceSnapshot Resource(string text, long id = 1, string etag = "etag-1", long calendar = 1, IReadOnlyList<string>? me = null, bool unsynced = false) =>
        new(new CalendarResourceId(id), new CalendarId(calendar), new AccountId(1), etag, text, me ?? Me, unsynced);

    /// <summary>以元件的行組成資源並展開（浮動與全天的以 <paramref name="zone"/> 解讀）。</summary>
    public static CalendarResourceExpansion Expand(string[] lines, string from, string to, string zone = "UTC") =>
        CalendarResourceExpander.Expand(Resource(CalendarSamples.Text(lines)), Window(from, to), Zone(zone), TestContext.Current.CancellationToken);

    /// <summary>每次發生的開始在它原時區的牆上時間（計時的）；全天的是午夜，浮動的是牆上時間。</summary>
    public static List<DateTime> Starts(CalendarResourceExpansion expansion) => [.. expansion.Occurrences.Select(occurrence => Wall(occurrence.Start))];

    /// <summary>每次發生的開始的確切時刻（UTC）。</summary>
    public static List<DateTime> Instants(CalendarResourceExpansion expansion) => [.. expansion.Occurrences.Select(occurrence => occurrence.StartsAt.UtcDateTime)];

    public static DateTime Wall(CalendarTime time) => time.Kind switch
    {
        CalendarTimeKind.Instant => time.Instant!.Value.DateTime,
        CalendarTimeKind.Floating => time.Floating!.Value,
        _ => time.Date!.Value.ToDateTime(TimeOnly.MinValue),
    };

    /// <summary>某年某月中這些日子在某個整點的牆上時間。</summary>
    public static List<DateTime> On(int year, int month, int hour, params int[] days) =>
        [.. days.Select(day => new DateTime(year, month, day, hour, 0, 0))];

    /// <summary>單一資源的系列的完整程度。</summary>
    public static CalendarExpansion Flag(CalendarResourceExpansion expansion) => Assert.Single(expansion.Series).Value;
}
