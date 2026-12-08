using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.Expansion;
using MailDesk.Infrastructure.Invites;
using MailDesk.Infrastructure.Invites.Calendar;
using MailDesk.Infrastructure.Tests.Calendar.Sync;
using MailDesk.Infrastructure.Tests.SampleData;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Invites;

/// <summary>
/// 邀請卡片的行事曆部分，以真正的行事曆儲存、同步（假的 CalDAV 伺服器）與發生的查詢：沒有開啟同步時沒有；我的副本與副本較舊的判斷；
/// 衝突的時段（系列取下一次、只針對某一次的取那一次、已經過去與全天不檢查）、檢查的條件（方法與我的答案）與排除（背對背、全天、空閒、
/// 已取消、我已拒絕、相同的事件、不是自己的或隱藏的行事曆）；可以加入的行事曆、預設與記住的選擇；回覆之後的寫入（寫回、加入、拒絕不加入、
/// 只針對某一次的只寫那一次、主辦人是自己不寫回）。
/// </summary>
public sealed class InviteCalendarPlannerTests
{
    private const string Invitation = "invite-1@example.org";

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_calendar_sync_there_is_no_calendar_part_and_nothing_is_written()
    {
        await using var fixture = new CalendarFixture(time: Clock());
        using InviteCalendarPlanner planner = Planner(fixture);
        string text = Event(Invitation, "Kickoff", method: "REQUEST");

        Assert.Null(await planner.DescribeAsync(fixture.Account, text, Card(text), [CalendarTesting.Me], _cancellationToken));
        Assert.Null(await planner.RecordAnswerAsync(fixture.Account, text, new MessageId(7), InviteAnswer.Accepted, new CalendarId(1), _cancellationToken));
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task Only_overlapping_busy_events_in_my_visible_calendars_conflict()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        FakeCalendar shared = server.AddCalendar("shared");
        shared.Owner = "/u/someone/";
        FakeCalendar hidden = server.AddCalendar("hidden");
        server.Put(work, "busy.ics", Event("busy@example.org", "Busy", start: "20261210T093000Z", end: "20261210T103000Z"));
        server.Put(work, "after.ics", Event("after@example.org", "After", start: "20261210T100000Z", end: "20261210T110000Z"));
        server.Put(work, "before.ics", Event("before@example.org", "Before", start: "20261210T080000Z", end: "20261210T090000Z"));
        server.Put(work, "allday.ics", Event("allday@example.org", "All day", start: "VALUE=DATE:20261210", end: "VALUE=DATE:20261211"));
        server.Put(work, "free.ics", Event("free@example.org", "Free", extra: "TRANSP:TRANSPARENT\r\n"));
        server.Put(work, "cancelled.ics", Event("cancelled@example.org", "Cancelled", extra: "STATUS:CANCELLED\r\n"));
        server.Put(work, "declined.ics", Event("declined@example.org", "Declined", myAnswer: "DECLINED"));
        server.Put(work, "copy.ics", Event(Invitation, "Kickoff"));
        server.Put(shared, "theirs.ics", Event("theirs@example.org", "Theirs"));
        server.Put(hidden, "hidden.ics", Event("hidden@example.org", "Hidden"));
        await using var fixture = new CalendarFixture(server, time: Clock());
        await fixture.EnableAndSyncAsync();
        await fixture.Directory.SetHiddenAsync(Single(await fixture.Directory.GetCalendarsAsync(_cancellationToken), "hidden").Id, hidden: true, _cancellationToken);
        using InviteCalendarPlanner planner = Planner(fixture);
        string text = Event(Invitation, "Kickoff", method: "REQUEST");

        InviteCalendar calendar = await DescribeAsync(planner, fixture, text);

        CalendarOccurrence conflict = Assert.Single(calendar.Conflicts);
        Assert.Equal(("Busy", 1), (conflict.Summary, calendar.ConflictCount));
        Assert.Equal(new InviteOccurrence(null, At("2026-12-10T09:00:00Z"), At("2026-12-10T10:00:00Z"), IsAllDay: false), calendar.Occurrence);

        // 相同 UID 的那一份是我的副本，所以不列出可以加入的行事曆
        Assert.Equal("work", calendar.Copy?.CalendarName);
        Assert.Empty(calendar.Calendars);
        Assert.Null(calendar.DefaultCalendar);
    }

    [Fact]
    public async Task Conflicts_list_the_first_three_in_order_with_the_total()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        for (int minute = 0; minute < 4; minute++)
        {
            server.Put(work, $"e{minute}.ics", Event($"e{minute}@example.org", $"E{minute}", start: $"20261210T09{minute}500Z", end: "20261210T095900Z"));
        }

        await using var fixture = new CalendarFixture(server, time: Clock());
        await fixture.EnableAndSyncAsync();
        using InviteCalendarPlanner planner = Planner(fixture);

        InviteCalendar calendar = await DescribeAsync(planner, fixture, Event(Invitation, "Kickoff", method: "REQUEST"));

        Assert.Equal(["E0", "E1", "E2"], calendar.Conflicts.Select(item => item.Summary));
        Assert.Equal(4, calendar.ConflictCount);
    }

    [Fact]
    public async Task Conflicts_are_checked_only_for_requests_I_have_not_accepted_or_declined_whose_time_is_ahead_and_not_all_day()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "busy.ics", Event("busy@example.org", "Busy", start: "20261201T090000Z", end: "20261211T000000Z"));
        await using var fixture = new CalendarFixture(server, time: Clock());
        await fixture.EnableAndSyncAsync();
        using InviteCalendarPlanner planner = Planner(fixture);
        string request = Event(Invitation, "Kickoff", method: "REQUEST");

        Assert.Single((await DescribeAsync(planner, fixture, request)).Conflicts);
        Assert.Single((await DescribeAsync(planner, fixture, request, InviteAnswer.Tentative)).Conflicts);
        Assert.Single((await DescribeAsync(planner, fixture, Event(Invitation, "Kickoff", method: "REQUEST", sequence: 2))).Conflicts);
        Assert.Empty((await DescribeAsync(planner, fixture, request, InviteAnswer.Accepted)).Conflicts);
        Assert.Empty((await DescribeAsync(planner, fixture, request, InviteAnswer.Declined)).Conflicts);
        Assert.Empty((await DescribeAsync(planner, fixture, Event(Invitation, "Kickoff", method: "PUBLISH"))).Conflicts);
        Assert.Empty((await DescribeAsync(planner, fixture, Event(Invitation, "Kickoff", method: "CANCEL"))).Conflicts);

        // 已經過去的（現在是 12 月 8 日中午）與全天的不檢查；已經過去的仍然有時段，供在行事曆中檢視
        InviteCalendar past = await DescribeAsync(planner, fixture, Event(Invitation, "Kickoff", method: "REQUEST", start: "20261208T090000Z", end: "20261208T100000Z"));
        Assert.Empty(past.Conflicts);
        Assert.Equal(At("2026-12-08T09:00:00Z"), past.Occurrence?.StartsAt);
        InviteCalendar allDay = await DescribeAsync(planner, fixture, Event(Invitation, "Kickoff", method: "REQUEST", start: "VALUE=DATE:20261210", end: "VALUE=DATE:20261211"));
        Assert.Empty(allDay.Conflicts);
        Assert.True(allDay.Occurrence?.IsAllDay);

        // 正在進行的還沒有過去
        Assert.Single((await DescribeAsync(planner, fixture, Event(Invitation, "Kickoff", method: "REQUEST", start: "20261208T113000Z", end: "20261208T123000Z"))).Conflicts);
    }

    [Fact]
    public async Task A_series_is_checked_at_its_next_occurrence_and_a_single_occurrence_invite_at_that_occurrence()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "monday.ics", Event("monday@example.org", "Monday", start: "20261214T093000Z", end: "20261214T100000Z"));
        server.Put(work, "later.ics", Event("later@example.org", "Later", start: "20261221T093000Z", end: "20261221T100000Z"));
        await using var fixture = new CalendarFixture(server, time: Clock());
        await fixture.EnableAndSyncAsync();
        using InviteCalendarPlanner planner = Planner(fixture);

        // 每週一 9 點的系列：現在（12 月 8 日，星期二）之後的下一次是 12 月 14 日
        InviteCalendar series = await DescribeAsync(planner, fixture, Event(Invitation, "Weekly", method: "REQUEST", start: "20260105T090000Z", end: "20260105T100000Z", extra: "RRULE:FREQ=WEEKLY\r\n"));
        Assert.Equal(At("2026-12-14T09:00:00Z"), series.Occurrence?.StartsAt);
        Assert.Equal(["Monday"], series.Conflicts.Select(item => item.Summary));

        // 只針對 12 月 21 日那一次的邀請
        string single = Event(Invitation, "Weekly", method: "REQUEST", start: "20261221T090000Z", end: "20261221T100000Z", extra: "RECURRENCE-ID:20261221T090000Z\r\n");
        InviteCalendar one = await DescribeAsync(planner, fixture, single, singleOccurrence: true);
        Assert.Equal(CalendarTime.At(At("2026-12-21T09:00:00Z")), one.Occurrence?.RecurrenceId);
        Assert.Equal(["Later"], one.Conflicts.Select(item => item.Summary));
    }

    [Fact]
    public async Task The_copy_is_outdated_only_when_the_organizer_changed_something_guests_can_see()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "copy.ics", Event(Invitation, "Kickoff"));
        await using var fixture = new CalendarFixture(server, time: Clock());
        await fixture.EnableAndSyncAsync();
        using InviteCalendarPlanner planner = Planner(fixture);

        InviteCalendar moved = await DescribeAsync(planner, fixture, Event(Invitation, "Kickoff", method: "REQUEST", sequence: 1, start: "20261210T100000Z", end: "20261210T110000Z"));
        InviteCalendar described = await DescribeAsync(planner, fixture, Event(Invitation, "Kickoff", method: "REQUEST", sequence: 1, extra: "DESCRIPTION:New agenda\r\n"));
        InviteCalendar same = await DescribeAsync(planner, fixture, Event(Invitation, "Kickoff", method: "REQUEST"));

        // 序號相同時以時間戳記比較：較新而且地點不同才算較舊；時間戳記較舊的邀請不讓副本變舊
        InviteCalendar restamped = await DescribeAsync(planner, fixture, Event(Invitation, "Kickoff", method: "REQUEST", stamp: "20261205T000000Z", extra: "LOCATION:Room 7\r\n"));
        InviteCalendar older = await DescribeAsync(planner, fixture, Event(Invitation, "Kickoff", method: "REQUEST", stamp: "20261120T000000Z", extra: "LOCATION:Room 7\r\n"));
        InviteCalendar restampedOnly = await DescribeAsync(planner, fixture, Event(Invitation, "Kickoff", method: "REQUEST", stamp: "20261205T000000Z"));

        Assert.True(moved.Copy?.IsOutdated);
        Assert.False(described.Copy?.IsOutdated);
        Assert.False(same.Copy?.IsOutdated);
        Assert.True(restamped.Copy?.IsOutdated);
        Assert.False(older.Copy?.IsOutdated);
        Assert.False(restampedOnly.Copy?.IsOutdated);
    }

    [Fact]
    public async Task Adding_offers_my_writable_calendars_defaults_to_the_first_and_then_to_the_one_chosen_last()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work");
        server.AddCalendar("family");
        server.AddCalendar("locked").ReadOnly = true;
        server.AddCalendar("theirs").Owner = "/u/someone/";
        await using var fixture = new CalendarFixture(server, time: Clock());
        await fixture.EnableAndSyncAsync();
        using InviteCalendarPlanner planner = Planner(fixture);
        string text = Event(Invitation, "Kickoff", method: "REQUEST");

        InviteCalendar first = await DescribeAsync(planner, fixture, text);
        Assert.Equal(["family", "work"], first.Calendars.Select(calendar => calendar.Name).Order());
        Assert.Equal(first.Calendars[0].Id, first.DefaultCalendar);

        // 不能回覆的邀請不提供加入
        Assert.Empty((await planner.DescribeAsync(fixture.Account, text, Card(text) with { ReplyTarget = null }, [CalendarTesting.Me], _cancellationToken))!.Calendars);

        CalendarInfo second = first.Calendars[1];
        CalendarWriteResult? added = await planner.RecordAnswerAsync(fixture.Account, text, new MessageId(7), InviteAnswer.Tentative, second.Id, _cancellationToken);
        Assert.Equal(CalendarWriteOutcome.Queued, added?.Outcome);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        // 另一份邀請的預設是上次選擇的；那個行事曆不可寫入之後回到排列第一個
        string other = Event("invite-2@example.org", "Review", method: "REQUEST");
        Assert.Equal(second.Id, (await DescribeAsync(planner, fixture, other)).DefaultCalendar);
        server.Calendars.Values.Single(calendar => calendar.Name == second.Name).ReadOnly = true;
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Equal(first.Calendars[0].Id, (await DescribeAsync(planner, fixture, other)).DefaultCalendar);
    }

    [Fact]
    public async Task After_a_reply_the_invite_is_added_to_the_chosen_calendar_except_when_declined_or_not_asked()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server, time: Clock());
        await fixture.EnableAndSyncAsync();
        using InviteCalendarPlanner planner = Planner(fixture);
        CalendarId calendar = Assert.Single(await fixture.Writes.GetWritableCalendarsAsync(fixture.Account, _cancellationToken)).Id;
        string text = Event(Invitation, "Kickoff", method: "REQUEST");

        Assert.Null(await planner.RecordAnswerAsync(fixture.Account, text, new MessageId(7), InviteAnswer.Declined, calendar, _cancellationToken));
        Assert.Null(await planner.RecordAnswerAsync(fixture.Account, text, new MessageId(7), InviteAnswer.Accepted, addTo: null, _cancellationToken));
        Assert.Equal(0, fixture.Count("calendar_change"));

        CalendarWriteResult? added = await planner.RecordAnswerAsync(fixture.Account, text, new MessageId(7), InviteAnswer.Accepted, calendar, _cancellationToken);
        Assert.Equal(CalendarWriteOutcome.Queued, added?.Outcome);

        // 加入之後卡片看到尚未同步的副本；同步之後伺服器上有我接受的事件
        InviteCalendar pending = await DescribeAsync(planner, fixture, text);
        Assert.True(pending.Copy?.HasUnsyncedChange);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        Assert.Contains("PARTSTAT=ACCEPTED", Assert.Single(work.Resources).Value.Content, StringComparison.Ordinal);
        Assert.False((await DescribeAsync(planner, fixture, text)).Copy?.HasUnsyncedChange);
    }

    [Fact]
    public async Task With_a_copy_any_answer_is_written_back_and_a_single_occurrence_answer_changes_only_that_occurrence()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "copy.ics", Event(Invitation, "Weekly", start: "20260105T090000Z", end: "20260105T100000Z", extra: "RRULE:FREQ=WEEKLY\r\n"));
        await using var fixture = new CalendarFixture(server, time: Clock());
        await fixture.EnableAndSyncAsync();
        using InviteCalendarPlanner planner = Planner(fixture);
        string single = Event(Invitation, "Weekly", method: "REQUEST", start: "20261221T090000Z", end: "20261221T100000Z", extra: "RECURRENCE-ID:20261221T090000Z\r\n");

        // 有副本時不論是否要求加入都寫回，不另外加入
        CalendarWriteResult? written = await planner.RecordAnswerAsync(fixture.Account, single, new MessageId(7), InviteAnswer.Declined, new CalendarId(999), _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarWriteOutcome.Queued, written?.Outcome);
        string content = Assert.Single(work.Resources).Value.Content;
        string[] events = content.Split("BEGIN:VEVENT", StringSplitOptions.None)[1..];
        Assert.Equal(2, events.Length);
        Assert.Contains("PARTSTAT=NEEDS-ACTION", MyAttendee(events[0]), StringComparison.Ordinal);
        Assert.DoesNotContain("RECURRENCE-ID", events[0], StringComparison.Ordinal);
        Assert.Contains("RECURRENCE-ID:20261221T090000Z", events[1], StringComparison.Ordinal);
        Assert.Contains("PARTSTAT=DECLINED", MyAttendee(events[1]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task After_my_copy_was_deleted_on_the_server_the_invite_can_be_added_again_to_the_default_calendar()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "copy.ics", Event(Invitation, "Kickoff"));
        await using var fixture = new CalendarFixture(server, time: Clock());
        await fixture.EnableAndSyncAsync();
        using InviteCalendarPlanner planner = Planner(fixture);
        string text = Event(Invitation, "Kickoff", method: "REQUEST");
        await planner.RecordAnswerAsync(fixture.Account, text, new MessageId(7), InviteAnswer.Accepted, null, _cancellationToken);

        // 送出之前副本在伺服器被刪除：寫回被放棄並列入需要處理
        FakeCalDav.Delete(work, "copy.ics");
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        CalendarWriteProblem problem = Assert.Single(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal(CalendarWriteProblemReason.CopyDeleted, problem.Reason);
        Assert.Null((await DescribeAsync(planner, fixture, text)).Copy);

        CalendarWriteResult? added = await planner.AddToDefaultAsync(fixture.Account, text, new MessageId(7), InviteAnswer.Accepted, _cancellationToken);
        await fixture.Writes.DiscardAsync(problem.Change, _cancellationToken);
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarWriteOutcome.Queued, added?.Outcome);
        Assert.Contains("PARTSTAT=ACCEPTED", Assert.Single(work.Resources).Value.Content, StringComparison.Ordinal);
        Assert.Empty(await fixture.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Null(await planner.AddToDefaultAsync(fixture.Account, text, new MessageId(7), InviteAnswer.Declined, _cancellationToken));
        Assert.Null(await planner.AddToDefaultAsync(fixture.Account, text, new MessageId(7), answer: null, _cancellationToken));
    }

    [Fact]
    public async Task When_I_am_the_organizer_my_copy_is_not_written_back()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        string mine = Event(Invitation, "Kickoff", organizer: CalendarTesting.Me);
        server.Put(work, "copy.ics", mine);
        await using var fixture = new CalendarFixture(server, time: Clock());
        await fixture.EnableAndSyncAsync();
        using InviteCalendarPlanner planner = Planner(fixture);

        CalendarWriteResult? result = await planner.RecordAnswerAsync(
            fixture.Account, Event(Invitation, "Kickoff", method: "REQUEST", organizer: CalendarTesting.Me), new MessageId(7), InviteAnswer.Accepted, null, _cancellationToken);

        Assert.Equal(CalendarWriteOutcome.OrganizerIsMe, result?.Outcome);
        Assert.Equal(0, fixture.Count("calendar_change"));
    }

    [Fact]
    public async Task Changes_to_the_writes_or_the_calendar_contents_are_announced()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server, time: Clock());
        await fixture.EnableAndSyncAsync();
        using InviteCalendarPlanner planner = Planner(fixture);
        int changes = 0;
        planner.Changed += (_, _) => Interlocked.Increment(ref changes);
        CalendarId calendar = Assert.Single(await fixture.Writes.GetWritableCalendarsAsync(fixture.Account, _cancellationToken)).Id;

        await planner.RecordAnswerAsync(fixture.Account, Event(Invitation, "Kickoff", method: "REQUEST"), new MessageId(7), InviteAnswer.Accepted, calendar, _cancellationToken);

        Assert.True(changes > 0);
    }

    private static FixedTimeProvider Clock() => new FixedTimeProvider(CalendarTesting.Now, TimeZoneInfo.Utc);

    private static DateTimeOffset At(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

    private static CalendarInfo Single(IReadOnlyList<CalendarInfo> calendars, string name) => calendars.Single(calendar => calendar.Name == name);

    private static InviteCalendarPlanner Planner(CalendarFixture fixture) => new(
        fixture.Sync,
        fixture.Writes,
        new CalendarOccurrenceQuery(fixture.Store, fixture.Directory, new CalendarExpansionCache(), fixture.Time, NullLogger<CalendarOccurrenceQuery>.Instance),
        fixture.Settings,
        fixture.Time,
        NullLogger<InviteCalendarPlanner>.Instance);

    /// <summary>卡片的邀請：以邀請的解析器解析，可以回覆、答案由參數決定。</summary>
    private static MessageInvite Card(string text, InviteAnswer? answer = null)
    {
        CalendarInvite invite = CalendarInviteParser.Parse(text, TimeZoneInfo.Utc) ?? throw new InvalidOperationException("The sample invite does not parse.");
        return new MessageInvite(new MessageId(7), invite)
        {
            Answer = answer,
            ReplyTarget = new InviteReplyTarget(new EmailAddress("Boss", CalendarTesting.Organizer), new IdentityId(1), CalendarTesting.Me, IsAttendee: true),
        };
    }

    private async Task<InviteCalendar> DescribeAsync(InviteCalendarPlanner planner, CalendarFixture fixture, string text, InviteAnswer? answer = null, bool singleOccurrence = false)
    {
        MessageInvite card = Card(text, answer);
        Assert.Equal(singleOccurrence, card.Invite.IsSingleOccurrence);
        return Assert.IsType<InviteCalendar>(await planner.DescribeAsync(fixture.Account, text, card, [CalendarTesting.Me], _cancellationToken));
    }

    private static string MyAttendee(string component) =>
        component.Replace("\r\n ", string.Empty, StringComparison.Ordinal).Split("\r\n").Single(line => line.StartsWith("ATTENDEE", StringComparison.Ordinal) && line.EndsWith(CalendarTesting.Me, StringComparison.Ordinal));

    /// <summary>
    /// 一個事件（CRLF 換行）：主辦人預設是 boss@example.org，我（me@example.com）是與會者。<paramref name="start"/> 與 <paramref name="end"/>
    /// 是 UTC 的時刻，或以 <c>VALUE=DATE:</c> 開頭的日期。
    /// </summary>
    private static string Event(
        string uid,
        string summary,
        string? method = null,
        int sequence = 0,
        string start = "20261210T090000Z",
        string end = "20261210T100000Z",
        string extra = "",
        string myAnswer = "NEEDS-ACTION",
        string organizer = CalendarTesting.Organizer,
        string stamp = "20261201T000000Z") =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//MailDesk//Tests//EN\r\n"
        + (method is null ? string.Empty : "METHOD:" + method + "\r\n")
        + "BEGIN:VEVENT\r\nUID:" + uid + "\r\nDTSTAMP:" + stamp + "\r\nSEQUENCE:" + sequence.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + "\r\nDTSTART" + (start.StartsWith("VALUE=", StringComparison.Ordinal) ? ";" : ":") + start
        + "\r\nDTEND" + (end.StartsWith("VALUE=", StringComparison.Ordinal) ? ";" : ":") + end
        + "\r\nSUMMARY:" + summary
        + "\r\nORGANIZER;CN=Boss:mailto:" + organizer
        + "\r\nATTENDEE;CN=Me;PARTSTAT=" + myAnswer + ";RSVP=TRUE:mailto:" + CalendarTesting.Me
        + "\r\nATTENDEE;CN=Other;PARTSTAT=ACCEPTED:mailto:other@example.org\r\n"
        + extra
        + "END:VEVENT\r\nEND:VCALENDAR\r\n";
}
