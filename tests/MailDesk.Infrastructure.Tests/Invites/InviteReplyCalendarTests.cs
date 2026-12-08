using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Invites;
using static MailDesk.Infrastructure.Tests.Invites.InviteSamples;
using IcalCalendar = Ical.Net.Calendar;

namespace MailDesk.Infrastructure.Tests.Invites;

/// <summary>
/// iTIP 的回覆：方法是 REPLY、只有我自己的與會者與答案、UID 與 SEQUENCE 沿用、主辦人保留、DTSTAMP 是現在；
/// 時區保留，主辦人不需要的描述、提醒與其他元件移除；系列中的每個事件都回覆。
/// </summary>
public sealed class InviteReplyCalendarTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 11, 4, 5, TimeSpan.FromHours(8));

    private static readonly EmailAddress Me = new("林雨晴", "me@example.com");

    [Theory]
    [InlineData(InviteAnswer.Accepted, "ACCEPTED")]
    [InlineData(InviteAnswer.Tentative, "TENTATIVE")]
    [InlineData(InviteAnswer.Declined, "DECLINED")]
    public void The_reply_has_only_my_attendee_with_the_answer_and_keeps_the_uid_sequence_and_organizer(InviteAnswer answer, string status)
    {
        IcalCalendar reply = Build(Request(sequence: 3), Me, answer);

        Assert.Equal("REPLY", reply.Method);
        Assert.Equal(InviteReplyCalendar.ProductId, reply.ProductId);
        CalendarEvent item = Assert.Single(reply.Events);
        Assert.Equal("meeting-1@example.org", item.Uid);
        Assert.Equal(3, item.Sequence);
        Assert.Equal("mailto:organizer@example.org", item.Organizer!.Value!.OriginalString);
        Attendee attendee = Assert.Single(item.Attendees);
        Assert.Equal("mailto:me@example.com", attendee.Value!.OriginalString);
        Assert.Equal("林雨晴", attendee.CommonName);
        Assert.Equal(status, attendee.ParticipationStatus);
        Assert.Equal("REQ-PARTICIPANT", attendee.Role);
        Assert.Equal(new DateTime(2026, 12, 6, 3, 4, 5), item.DtStamp!.Value);
        Assert.True(item.DtStamp.IsUtc);
    }

    [Fact]
    public void The_serialized_reply_has_no_rsvp_description_alarm_or_other_component()
    {
        string original = InviteSamples.Calendar(
            "REQUEST",
            Event("meeting-1@example.org", 0, "20261201T010000Z", [.. DefaultLines, "DESCRIPTION:內部議程", "X-ALT-DESC;FMTTYPE=text/html:<p>議程</p>", "BEGIN:VALARM", "ACTION:DISPLAY", "TRIGGER:-PT15M", "END:VALARM"]),
            "BEGIN:VTODO\nUID:todo@example.org\nDTSTAMP:20261201T010000Z\nEND:VTODO",
            Event("another@example.org"));

        string reply = InviteReplyCalendar.Build(original, Me, InviteAnswer.Accepted, Now)!;

        Assert.Contains("METHOD:REPLY\r\n", reply, StringComparison.Ordinal);
        Assert.DoesNotContain("RSVP", reply, StringComparison.Ordinal);
        Assert.DoesNotContain("DESCRIPTION", reply, StringComparison.Ordinal);
        Assert.DoesNotContain("VALARM", reply, StringComparison.Ordinal);
        Assert.DoesNotContain("VTODO", reply, StringComparison.Ordinal);
        Assert.DoesNotContain("another@example.org", reply, StringComparison.Ordinal);
        Assert.DoesNotContain("bob@example.net", reply, StringComparison.Ordinal);
        Assert.EndsWith("END:VCALENDAR\r\n", reply, StringComparison.Ordinal);
    }

    [Fact]
    public void The_time_zone_the_event_uses_is_kept()
    {
        string original = InviteSamples.Calendar("REQUEST", EasternZone, Event("u@example.org", 1, "20261201T010000Z", "DTSTART;TZID=\"(UTC-05:00) Eastern Time (US & Canada)\":20260710T090000", "ORGANIZER:mailto:organizer@example.org", "ATTENDEE:mailto:me@example.com"));

        IcalCalendar reply = Build(original, Me, InviteAnswer.Tentative);

        VTimeZone zone = Assert.Single(reply.TimeZones);
        Assert.Equal("(UTC-05:00) Eastern Time (US & Canada)", zone.TzId);
        Assert.Equal("(UTC-05:00) Eastern Time (US & Canada)", Assert.Single(reply.Events).DtStart!.TzId);
    }

    [Fact]
    public void Every_event_of_the_series_is_answered_with_its_recurrence_id()
    {
        string occurrence = Event("u@example.org", 1, "20261201T010000Z", "RECURRENCE-ID;TZID=Asia/Taipei:20261214T090000", "DTSTART;TZID=Asia/Taipei:20261214T140000", "ORGANIZER:mailto:organizer@example.org", "ATTENDEE:mailto:me@example.com", "ATTENDEE:mailto:bob@example.net");
        string series = Event("u@example.org", 1, "20261201T010000Z", "DTSTART;TZID=Asia/Taipei:20261207T090000", "RRULE:FREQ=WEEKLY", "ORGANIZER:mailto:organizer@example.org", "ATTENDEE:mailto:me@example.com");

        IcalCalendar reply = Build(InviteSamples.Calendar("REQUEST", series, occurrence), Me, InviteAnswer.Declined);

        Assert.Equal(2, reply.Events.Count);
        Assert.All(reply.Events, item => Assert.Equal("DECLINED", Assert.Single(item.Attendees).ParticipationStatus));
        Assert.Contains(reply.Events, item => item.RecurrenceIdentifier is not null);
    }

    [Fact]
    public void Someone_not_on_the_list_replies_with_their_own_address_and_name()
    {
        IcalCalendar reply = Build(Request(), new EmailAddress("Team Inbox", "team@example.com"), InviteAnswer.Accepted);

        Attendee attendee = Assert.Single(Assert.Single(reply.Events).Attendees);
        Assert.Equal("mailto:team@example.com", attendee.Value!.OriginalString);
        Assert.Equal("Team Inbox", attendee.CommonName);
    }

    [Fact]
    public void A_matching_attendee_is_found_by_the_equivalent_address()
    {
        IcalCalendar reply = Build(Request(), new EmailAddress(null, "ME+work@Example.com"), InviteAnswer.Accepted);

        Attendee attendee = Assert.Single(Assert.Single(reply.Events).Attendees);
        Assert.Equal("林雨晴", attendee.CommonName);
        Assert.Equal("REQ-PARTICIPANT", attendee.Role);
    }

    [Theory]
    [InlineData("")]
    [InlineData("damaged")]
    [InlineData("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nDTSTART:20261210T090000Z\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    public void A_file_that_cannot_be_parsed_gives_no_reply(string original)
    {
        Assert.Null(InviteReplyCalendar.Build(original, Me, InviteAnswer.Accepted, Now));
    }

    private static IcalCalendar Build(string original, EmailAddress me, InviteAnswer answer) =>
        IcalCalendar.Load(InviteReplyCalendar.Build(original, me, answer, Now) ?? throw new InvalidOperationException("No reply was built."))!;
}
