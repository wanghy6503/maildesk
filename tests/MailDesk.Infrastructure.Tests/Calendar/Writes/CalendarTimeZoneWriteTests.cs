using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Tests.Calendar.Sync;

namespace MailDesk.Infrastructure.Tests.Calendar.Writes;

/// <summary>
/// Outlook 的邀請帶有檔內的時區定義（顯示名稱與「Customized Time Zone」）：加入行事曆與只針對某一次的回覆都照常寫入，
/// 不會因為時區名稱不在時區資料庫而被當成無法安全修改的內容。
/// </summary>
public sealed class CalendarTimeZoneWriteTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_outlook_invitation_with_its_own_time_zone_is_added_and_answered()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await fixture.Writes.GetWritableCalendarsAsync(fixture.Account, _cancellationToken));

        CalendarWriteResult added = await fixture.Writes.AddToCalendarAsync(
            new CalendarAddRequest(fixture.Account, calendar.Id, Invitation("eastern", CalendarSamples.OutlookEastern, "(UTC-05:00) Eastern Time (US & Canada)", recurrenceId: null), InviteAnswer.Accepted, null),
            _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        CalendarWriteResult answered = await fixture.Writes.WriteBackAnswerAsync(
            new CalendarAnswerRequest(fixture.Account, Invitation("eastern", CalendarSamples.OutlookEastern, "(UTC-05:00) Eastern Time (US & Canada)", recurrenceId: "20261217T090000"), InviteAnswer.Declined, null),
            _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarWriteOutcome.Queued, added.Outcome);
        Assert.Equal(CalendarWriteOutcome.Queued, answered.Outcome);
        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        string stored = Assert.Single(work.Resources.Values).Content;
        Assert.Contains("TZID:(UTC-05:00) Eastern Time (US & Canada)", stored, StringComparison.Ordinal);
        Assert.Contains("PARTSTAT=DECLINED", stored, StringComparison.Ordinal);
        Assert.Contains("PARTSTAT=ACCEPTED", stored, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task A_customized_time_zone_invitation_is_added()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await fixture.Writes.GetWritableCalendarsAsync(fixture.Account, _cancellationToken));

        CalendarWriteResult added = await fixture.Writes.AddToCalendarAsync(
            new CalendarAddRequest(fixture.Account, calendar.Id, Invitation("custom", CalendarSamples.CustomizedSouthern, "Customized Time Zone", recurrenceId: null), InviteAnswer.Tentative, null),
            _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarWriteOutcome.Queued, added.Outcome);
        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Contains("PARTSTAT=TENTATIVE", Assert.Single(work.Resources.Values).Content, StringComparison.Ordinal);
    }

    /// <summary>每週四 09:00（檔內時區）的系列，或只針對其中一次的邀請。</summary>
    private static string Invitation(string uid, string[] zone, string tzid, string? recurrenceId)
    {
        var lines = new List<string> { "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//MailDesk//Tests//EN", "METHOD:REQUEST" };
        lines.AddRange(zone);
        lines.AddRange(
        [
            "BEGIN:VEVENT",
            "UID:" + uid,
            "DTSTAMP:20261201T000000Z",
            "SEQUENCE:0",
        ]);
        if (recurrenceId is null)
        {
            lines.Add("DTSTART;TZID=" + Quoted(tzid) + ":20261210T090000");
            lines.Add("DTEND;TZID=" + Quoted(tzid) + ":20261210T100000");
            lines.Add("RRULE:FREQ=WEEKLY;COUNT=4");
        }
        else
        {
            lines.Add("RECURRENCE-ID;TZID=" + Quoted(tzid) + ":" + recurrenceId);
            lines.Add("DTSTART;TZID=" + Quoted(tzid) + ":" + recurrenceId);
            lines.Add("DTEND;TZID=" + Quoted(tzid) + ":" + recurrenceId[..9] + "100000");
        }

        lines.AddRange(
        [
            "SUMMARY:Weekly",
            "ORGANIZER:mailto:" + CalendarTesting.Organizer,
            "ATTENDEE;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:" + CalendarTesting.Me,
            "END:VEVENT",
            "END:VCALENDAR",
        ]);
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>含有冒號等字元的參數值要加上引號。</summary>
    private static string Quoted(string value) => value.IndexOfAny([':', ';', ',']) >= 0 ? "\"" + value + "\"" : value;
}
