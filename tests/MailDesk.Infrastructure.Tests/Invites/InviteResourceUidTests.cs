using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Invites;

namespace MailDesk.Infrastructure.Tests.Invites;

/// <summary>
/// 一個行事曆檔有多個 <c>UID</c> 時，邀請卡片、回覆、行事曆資源與加入行事曆的新資源都取同一組事件：
/// 卡片以它找我的副本、判斷副本是否較舊，加入行事曆時只留下它，所以四者不一致時卡片與行事曆中的事件對不上。
/// 沒有 <c>UID</c> 的事件不算（程式庫會為它填入亂數的 <c>UID</c>），沒有開始時間的事件也不算。
/// </summary>
public sealed class InviteResourceUidTests
{
    private static readonly EmailAddress Me = new("Me", "me@example.com");

    /// <summary>行事曆檔與四者都應該取的 <c>UID</c>（沒有可以使用的事件時為 <see langword="null"/>）。</summary>
    public static TheoryData<string, string?> Files => new()
    {
        // 兩個不同 UID 的事件：取第一個
        { Calendar(Event("UID:first@example.org", "DTSTART:20261210T090000Z"), Event("UID:second@example.org", "DTSTART:20261211T090000Z")), "first@example.org" },

        // 另一個系列的某一次排在系列之前：取第一個出現的 UID，整組（系列與那一次）
        {
            Calendar(
                Event("UID:moved@example.org", "RECURRENCE-ID:20261217T090000Z", "DTSTART:20261217T140000Z"),
                Event("UID:series@example.org", "DTSTART:20261210T090000Z", "RRULE:FREQ=WEEKLY"),
                Event("UID:moved@example.org", "DTSTART:20261210T090000Z", "RRULE:FREQ=WEEKLY")),
            "moved@example.org"
        },

        // 第一個事件沒有 UID：不能成為代表的事件
        { Calendar(Event(null, "DTSTART:20261210T090000Z", "SUMMARY:No uid"), Event("UID:second@example.org", "DTSTART:20261211T090000Z")), "second@example.org" },

        // 第一個事件的 UID 只有空白
        { Calendar(Event("UID:   ", "DTSTART:20261210T090000Z"), Event("UID:second@example.org", "DTSTART:20261211T090000Z")), "second@example.org" },

        // 第一個事件沒有開始時間
        { Calendar(Event("UID:no-start@example.org", "SUMMARY:No start"), Event("UID:second@example.org", "DTSTART:20261211T090000Z")), "second@example.org" },

        // 只有待辦有 UID，事件沒有：沒有可以使用的事件
        { Calendar("BEGIN:VTODO\r\nUID:task@example.org\r\nDTSTAMP:20261201T010000Z\r\nEND:VTODO\r\n", Event(null, "DTSTART:20261210T090000Z")), null },
    };

    [Theory]
    [MemberData(nameof(Files))]
    public void The_invite_its_reply_the_calendar_resource_and_the_new_resource_take_the_same_uid(string text, string? expected)
    {
        string? invite = CalendarInviteParser.Parse(text, TimeZoneInfo.Utc)?.Uid;
        CalendarParseResult resource = CalendarResourceParser.Parse(text, [Me.Address]);
        string? resourceUid = resource.Status == CalendarResourceStatus.Readable ? resource.Groups[0].Uid : null;
        string? addedUid = CalendarResourceEditor.ForNewResource(text).Text is { } added
            ? Assert.Single(CalendarResourceParser.Parse(added, [Me.Address]).Groups).Uid
            : null;
        string? replyUid = InviteReplyCalendar.Build(text, Me, InviteAnswer.Accepted, DateTimeOffset.UnixEpoch) is { } reply
            ? Assert.Single(CalendarResourceParser.Parse(reply, [Me.Address]).Groups).Uid
            : null;

        Assert.Equal((expected, expected, expected, expected), (invite, resourceUid, addedUid, replyUid));
    }

    [Fact]
    public void Events_and_to_dos_in_between_still_give_the_invite_and_its_reply_the_event_that_has_a_uid()
    {
        // 程式庫把同名的元件放在一起，載入之後的順序與原文不同；對應時只比對事件
        string text = Calendar(
            Event(null, "DTSTART:20261210T090000Z"),
            "BEGIN:VTODO\r\nUID:task@example.org\r\nDTSTAMP:20261201T010000Z\r\nEND:VTODO\r\n",
            Event("UID:second@example.org", "DTSTART:20261211T090000Z"));

        string? replyUid = InviteReplyCalendar.Build(text, Me, InviteAnswer.Accepted, DateTimeOffset.UnixEpoch) is { } reply
            ? Assert.Single(CalendarResourceParser.Parse(reply, [Me.Address]).Groups).Uid
            : null;

        Assert.Equal("second@example.org", CalendarInviteParser.Parse(text, TimeZoneInfo.Utc)?.Uid);
        Assert.Equal("second@example.org", replyUid);
    }

    private static string Calendar(params string[] components) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//MailDesk//Tests//EN\r\nMETHOD:REQUEST\r\n" + string.Concat(components) + "END:VCALENDAR\r\n";

    private static string Event(string? uid, params string[] lines) =>
        "BEGIN:VEVENT\r\n"
        + (uid is null ? string.Empty : uid + "\r\n")
        + "DTSTAMP:20261201T010000Z\r\nORGANIZER:mailto:boss@example.org\r\nATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:me@example.com\r\n"
        + string.Concat(lines.Select(line => line + "\r\n"))
        + "END:VEVENT\r\n";
}
