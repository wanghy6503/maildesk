using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Invites;

namespace MailDesk.Infrastructure.Tests.Invites;

/// <summary>提議新時間與拒絕提議的解析：方法、提議的時間、提議的人與說明。</summary>
public sealed class CounterParsingTests
{
    private const string Counter =
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Example//Calendar//EN\r\nMETHOD:COUNTER\r\nBEGIN:VEVENT\r\nUID:counter@example.org\r\n"
        + "DTSTAMP:20261205T000000Z\r\nSEQUENCE:2\r\nDTSTART:20261211T080000Z\r\nDTEND:20261211T090000Z\r\nSUMMARY:Planning\r\n"
        + "ORGANIZER:mailto:me@example.com\r\nATTENDEE;CN=Bob;PARTSTAT=TENTATIVE:mailto:bob@example.net\r\n"
        + "COMMENT:Later please\r\nCOMMENT:Thanks\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    [Fact]
    public void A_counter_is_parsed_with_the_proposed_time_the_proposer_and_the_comments()
    {
        CalendarInvite? invite = CalendarInviteParser.Parse(Counter, TimeZoneInfo.Utc);

        Assert.NotNull(invite);
        Assert.Equal(InviteMethod.Counter, invite.Method);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero), invite.Time.Start);
        Assert.Equal("bob@example.net", Assert.Single(invite.Attendees).Person.Address);
        Assert.Equal("Later please\nThanks", invite.Comment);
        Assert.False(invite.IsCancelled);
    }

    [Fact]
    public void A_declinecounter_is_parsed_as_its_own_method_and_other_methods_stay_other()
    {
        Assert.Equal(InviteMethod.DeclineCounter, CalendarInviteParser.Parse(Counter.Replace("METHOD:COUNTER", "METHOD:DECLINECOUNTER", StringComparison.Ordinal), TimeZoneInfo.Utc)?.Method);
        Assert.Equal(InviteMethod.Other, CalendarInviteParser.Parse(Counter.Replace("METHOD:COUNTER", "METHOD:PUBLISH", StringComparison.Ordinal), TimeZoneInfo.Utc)?.Method);
        Assert.Equal(string.Empty, CalendarInviteParser.Parse(Counter.Replace("COMMENT:Later please\r\nCOMMENT:Thanks\r\n", string.Empty, StringComparison.Ordinal), TimeZoneInfo.Utc)?.Comment);
    }
}
