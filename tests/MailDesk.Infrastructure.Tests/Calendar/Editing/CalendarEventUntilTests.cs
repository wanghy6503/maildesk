using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Editing;
using NodaTime;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>
/// 浮動與全天的系列以 UTC 寫的截止：引擎與檢視的展開一樣以本機時區解讀，所以引擎讀出的截止、能不能編輯最後一次，
/// 都與展開列出的最後一次一致。本機時區在 UTC 的東邊與西邊各檢查一次（截止那一天附近原本會差一天的情形）。
/// </summary>
public sealed class CalendarEventUntilTests
{
    [Theory]
    [InlineData("Asia/Taipei", "20261210T160000Z", 11)]
    [InlineData("America/New_York", "20261211T030000Z", 10)]
    public void An_all_day_series_ends_on_the_day_the_view_shows_last(string zone, string until, int lastDay)
    {
        string text = Text(Event("holiday", "DTSTART;VALUE=DATE:20261201", "DTEND;VALUE=DATE:20261202", "RRULE:FREQ=DAILY;UNTIL=" + until, "SUMMARY:Holiday"));
        CalendarEditContext context = Context() with { LocalZone = DateTimeZoneProviders.Tzdb[zone] };

        DateOnly last = Occurrences(text, "2026-11-25T00:00:00Z", "2026-12-20T00:00:00Z", zone).Max(occurrence => occurrence.Start.Date!.Value);

        Assert.Equal(new DateOnly(2026, 12, lastDay), last);
        Assert.Equal(CalendarTime.OnDate(last), Read(text, "holiday", Day(2026, 12, 1), context).Fields.Recurrence!.Until);
        Assert.NotNull(CalendarEventEditor.Read(text, "holiday", CalendarTime.OnDate(last), context));
        Assert.Null(CalendarEventEditor.Read(text, "holiday", CalendarTime.OnDate(last.AddDays(1)), context));
    }

    [Theory]
    [InlineData("Asia/Taipei", "20261210T020000Z", 10)]
    [InlineData("America/New_York", "20261210T120000Z", 9)]
    public void A_floating_series_ends_with_the_occurrence_the_view_shows_last(string zone, string until, int lastDay)
    {
        string text = Text(Event("standup", "DTSTART:20261201T090000", "DTEND:20261201T093000", "RRULE:FREQ=DAILY;UNTIL=" + until, "SUMMARY:Stand-up"));
        CalendarEditContext context = Context() with { LocalZone = DateTimeZoneProviders.Tzdb[zone] };

        DateTime last = Occurrences(text, "2026-11-25T00:00:00Z", "2026-12-20T00:00:00Z", zone).Max(occurrence => occurrence.Start.Floating!.Value);

        Assert.Equal(W(2026, 12, lastDay, 9), last);
        DateTime end = Read(text, "standup", Floating(2026, 12, 1, 9), context).Fields.Recurrence!.Until!.Value.Floating!.Value;
        Assert.InRange(end, last, last.AddDays(1).AddTicks(-1));
        Assert.NotNull(CalendarEventEditor.Read(text, "standup", CalendarTime.FloatingAt(last), context));
        Assert.Null(CalendarEventEditor.Read(text, "standup", CalendarTime.FloatingAt(last.AddDays(1)), context));
    }
}
