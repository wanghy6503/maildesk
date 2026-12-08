using System.Text;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.ICalendar;
using static MailDesk.Infrastructure.Tests.Calendar.CalendarSamples;

namespace MailDesk.Infrastructure.Tests.Calendar.ICalendar;

/// <summary>
/// 逐行修改原文：不是 mailto: 的主辦人與與會者、讀不懂的值、摺行、X- 屬性與參數的大小寫、VALARM 與屬性的順序都逐字保留；
/// 我的 ATTENDEE 行的各種寫法、重新產生的行依位元組摺行、輸出一律 CRLF、結構錯誤不擲出例外，以及帶入與換名的時區。
/// </summary>
public sealed class CalendarResourceEditorLineTests
{
    private static readonly string[] Me = ["me@example.com"];

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>伺服器上常見而程式庫無法照原樣寫出的內容。</summary>
    private static readonly string[] Unusual =
    [
        "ORGANIZER;CN=Organizer;SCHEDULE-AGENT=SERVER:urn:x-uid:0a1b2c3d-organizer",
        "ATTENDEE;CN=Room 1;CUTYPE=ROOM;PARTSTAT=ACCEPTED:urn:x-uid:room-1",
        "ATTENDEE;CN=Principal;PARTSTAT=NEEDS-ACTION:https://example.com/principals/users/someone/",
        "PRIORITY:not a number",
        "X-UNKNOWN;x-lower=value:keep me",
    ];

    [Fact]
    public void A_copy_with_attendees_and_organizers_that_are_not_mail_addresses_and_unreadable_values_is_written_with_those_lines_unchanged()
    {
        string copy = Text(Event("weekly@example.org", ["DTSTART:20260706T010000Z", "RRULE:FREQ=WEEKLY", .. Unusual, "ATTENDEE;CN=Me;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:me@example.com"]));
        string invitation = Text(["METHOD:REQUEST", .. Event("weekly@example.org", ["DTSTART:20260706T010000Z", "RRULE:FREQ=WEEKLY", .. Unusual, "ATTENDEE;CN=Me;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:me@example.com"])]);

        CalendarEditResult answered = CalendarResourceEditor.SetMyAnswer(copy, invitation, Me, InviteAnswer.Tentative);
        CalendarEditResult replaced = CalendarResourceEditor.ReplaceWithInvitation(copy, invitation);
        CalendarEditResult created = CalendarResourceEditor.ForNewResource(invitation);

        Assert.All([answered, replaced, created], result =>
        {
            Assert.Equal(CalendarEditStatus.Edited, result.Status);
            Assert.All(Unusual, line => Assert.Contains("\r\n" + line + "\r\n", result.Text!, StringComparison.Ordinal));
        });
        Assert.Equal(
            copy.Replace("PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:me", "PARTSTAT=TENTATIVE:mailto:me", StringComparison.Ordinal),
            answered.Text);
        Assert.Equal(copy, replaced.Text);
    }

    [Fact]
    public void Lines_that_are_not_changed_stay_exactly_as_they_were_including_folding_case_alarms_and_order()
    {
        string copy = Text(
        [
            "X-WR-CALNAME;x-Lower-Case=Mixed:Work",
            .. CustomizedSouthern,
            "BEGIN:VEVENT",
            "SUMMARY;LANGUAGE=en:A summary that is long enough to have been folded by the server that wrote it\r\n  and continues here",
            "uid:weekly@example.org",
            "DTSTART;TZID=Customized Time Zone:20260706T090000",
            "X-Custom-Thing;Param=\"quoted; value\":with:colons",
            "ATTENDEE;CN=Bob;PARTSTAT=ACCEPTED:mailto:bob@example.net",
            "ATTENDEE;CN=Me;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:me@example.com",
            "RRULE:FREQ=WEEKLY;COUNT=10",
            "BEGIN:VALARM",
            "TRIGGER:-PT10M",
            "ACTION:EMAIL",
            "ATTENDEE:mailto:me@example.com",
            "DESCRIPTION:Reminder",
            "END:VALARM",
            "DTSTAMP:20261201T010000Z",
            "END:VEVENT",
            .. Event("other@example.org", ["DTSTART:20261210T010000Z", "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:me@example.com"]),
        ]);
        string invitation = Text(["METHOD:REQUEST", .. Event("weekly@example.org", ["DTSTART:20260706T010000Z", "RRULE:FREQ=WEEKLY"])]);

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(copy, invitation, Me, InviteAnswer.Accepted);

        Assert.Equal(CalendarEditStatus.Edited, result.Status);
        List<string> before = LogicalLines(copy);
        List<string> after = LogicalLines(result.Text!);
        int changed = before.IndexOf("ATTENDEE;CN=Me;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:me@example.com");
        Assert.Equal("ATTENDEE;CN=Me;PARTSTAT=ACCEPTED:mailto:me@example.com", after[changed]);
        before.RemoveAt(changed);
        after.RemoveAt(changed);
        Assert.Equal(before, after);
    }

    [Theory]
    [InlineData("ATTENDEE;CN=\"Doe, J: PM\";ROLE=CHAIR;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:me@example.com", "ATTENDEE;CN=\"Doe, J: PM\";ROLE=CHAIR;PARTSTAT=ACCEPTED:mailto:me@example.com")]
    [InlineData("ATTENDEE;CN=\"Doe; Jane\";PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:me@example.com", "ATTENDEE;CN=\"Doe; Jane\";PARTSTAT=ACCEPTED:mailto:me@example.com")]
    [InlineData("ATTENDEE;CN=Me;PARTSTAT=NEEDS-ACTION;RSV\r\n P=TRUE:mailto:me@exam\r\n\tple.com", "ATTENDEE;CN=Me;PARTSTAT=ACCEPTED:mailto:me@example.com")]
    [InlineData("ATTENDEE;cn=Me;partstat=needs-action;rsvp=TRUE:mailto:me@example.com", "ATTENDEE;cn=Me;partstat=ACCEPTED:mailto:me@example.com")]
    [InlineData("ATTENDEE;CN=Me;RSVP=TRUE;X-NUM-GUESTS=0:mailto:me@example.com", "ATTENDEE;CN=Me;X-NUM-GUESTS=0;PARTSTAT=ACCEPTED:mailto:me@example.com")]
    [InlineData("ATTENDEE;RSVP=TRUE;CN=Me;RSVP=FALSE;PARTSTAT=TENTATIVE:mailto:me@example.com", "ATTENDEE;CN=Me;PARTSTAT=ACCEPTED:mailto:me@example.com")]
    [InlineData("attendee;PARTSTAT=\"NEEDS-ACTION\":MAILTO:Me@Example.com", "attendee;PARTSTAT=ACCEPTED:MAILTO:Me@Example.com")]
    public void My_attendee_line_changes_only_its_answer(string mine, string expected)
    {
        string copy = Text(Event("weekly@example.org", ["DTSTART:20260706T010000Z", "ATTENDEE;CN=\"Doe, John\";PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:john@example.net", mine]));

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(copy, copy, Me, InviteAnswer.Accepted);

        Assert.Equal(CalendarEditStatus.Edited, result.Status);
        Assert.Equal(copy.Replace(mine, expected, StringComparison.Ordinal), result.Text);
    }

    [Fact]
    public void A_changed_line_longer_than_seventy_five_bytes_is_folded_without_splitting_a_character()
    {
        // 每個中文字是 3 個位元組、表情符號是代理字組（4 個位元組），讓摺行的位置落在字元的中間
        string name = "王小明（產品部門）" + string.Concat(Enumerable.Repeat("會議室\U0001F4C5", 8));
        string mine = $"ATTENDEE;CN=\"{name}\";PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:me@example.com";
        string copy = Text(Event("weekly@example.org", ["DTSTART:20260706T010000Z", mine]));

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(copy, copy, Me, InviteAnswer.Declined);

        Assert.Equal(CalendarEditStatus.Edited, result.Status);
        List<string> physical = [.. result.Text!.Split("\r\n")];
        int first = physical.FindIndex(line => line.StartsWith("ATTENDEE;CN=\"王", StringComparison.Ordinal));
        List<string> folded = [physical[first], .. physical.Skip(first + 1).TakeWhile(line => line.StartsWith(' '))];
        Assert.True(folded.Count > 2);
        Assert.All(folded, line => Assert.InRange(StrictUtf8.GetByteCount(line), 1, 75));
        Assert.Equal($"ATTENDEE;CN=\"{name}\";PARTSTAT=DECLINED:mailto:me@example.com", folded[0] + string.Concat(folded.Skip(1).Select(line => line[1..])));
        Assert.Equal(InviteParticipation.Declined, Assert.Single(CalendarResourceParser.Parse(result.Text!, Me).Groups.Single().Components).MyParticipation);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    public void A_text_with_other_line_endings_gives_the_same_result_with_crlf(string ending)
    {
        string copy = Text(Event("weekly@example.org", ["DTSTART:20260706T010000Z", "SUMMARY:Folded\r\n  summary", "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:me@example.com"]));
        string invitation = Text(["METHOD:REQUEST", .. Event("weekly@example.org", ["DTSTART:20260706T010000Z"])]);

        CalendarEditResult expected = CalendarResourceEditor.SetMyAnswer(copy, invitation, Me, InviteAnswer.Accepted);
        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(copy.Replace("\r\n", ending, StringComparison.Ordinal), invitation.Replace("\r\n", ending, StringComparison.Ordinal), Me, InviteAnswer.Accepted);

        Assert.Equal(CalendarEditStatus.Edited, expected.Status);
        Assert.Equal(expected, result);
        Assert.EndsWith("END:VCALENDAR\r\n", result.Text!, StringComparison.Ordinal);
    }

    [Fact]
    public void An_answer_that_is_already_set_leaves_the_text_unchanged()
    {
        string copy = Text(Event("weekly@example.org", ["DTSTART:20260706T010000Z", "ATTENDEE;CN=Me;PARTSTAT=ACCEPTED:mai\r\n lto:me@example.com"]));

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(copy, copy, Me, InviteAnswer.Accepted);

        Assert.Equal(new CalendarEditResult(CalendarEditStatus.Edited, copy), result);
    }

    /// <summary>結構錯誤的原文一律是「無法解讀」：程式庫本身也無法讀取這些原文，不寫入，由呼叫端列入需要處理。</summary>
    [Theory]
    [InlineData("END:VEVENT\r\nEND:VCALENDAR\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VALARM\r\nACTION:DISPLAY\r\nEND:VTODO\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    [InlineData("END:VCALENDAR\r\n")]
    [InlineData("END:VEVENT\r\nEND:VCALENDAR\r\nBEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n")]
    [InlineData("END:VEVENT\r\nEND:VCALENDAR\r\nX-AFTER:1\r\n")]
    public void A_text_with_a_broken_structure_is_unreadable(string ending)
    {
        string broken = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:weekly@example.org\r\nDTSTART:20260706T010000Z\r\nATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:me@example.com\r\n" + ending;
        string good = Text(Event("weekly@example.org", ["DTSTART:20260706T010000Z", "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:me@example.com"]));

        Assert.Equal(CalendarEditStatus.Unreadable, CalendarResourceEditor.SetMyAnswer(broken, good, Me, InviteAnswer.Accepted).Status);
        Assert.Equal(CalendarEditStatus.Unreadable, CalendarResourceEditor.SetMyAnswer(good, broken, Me, InviteAnswer.Accepted).Status);
        Assert.Equal(CalendarEditStatus.Unreadable, CalendarResourceEditor.ReplaceWithInvitation(broken, good).Status);
        Assert.Equal(CalendarEditStatus.Unreadable, CalendarResourceEditor.ForNewResource(broken).Status);
    }

    [Fact]
    public void A_new_exception_is_the_invitation_block_as_it_is_except_its_recurrence_id_in_the_series_form()
    {
        string[] taipei = ["BEGIN:VTIMEZONE", "TZID:(UTC+08:00) Taipei", "BEGIN:STANDARD", "DTSTART:16010101T000000", "TZOFFSETFROM:+0800", "TZOFFSETTO:+0800", "END:STANDARD", "END:VTIMEZONE"];
        string copy = Text([.. taipei, .. Event("weekly@example.org", ["DTSTART;TZID=\"(UTC+08:00) Taipei\":20260706T090000", "RRULE:FREQ=WEEKLY", "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:me@example.com"])]);
        string[] occurrence =
        [
            "BEGIN:VEVENT",
            "UID:weekly@example.org",
            "RECURRENCE-ID;RANGE=THISANDFUTURE;TZID=UTC:20260713T010000Z",
            "DTSTART:20260713T020000Z",
            .. Unusual,
            "ATTENDEE;CN=Me;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:me@example.com",
            "BEGIN:VALARM",
            "TRIGGER:-PT5M",
            "ACTION:DISPLAY",
            "END:VALARM",
            "END:VEVENT",
        ];
        string invitation = Text(["METHOD:REQUEST", .. occurrence]);

        CalendarEditResult result = CalendarResourceEditor.SetMyAnswer(copy, invitation, Me, InviteAnswer.Accepted);

        Assert.Equal(CalendarEditStatus.Edited, result.Status);
        string[] expected =
        [
            .. occurrence[..2],
            "RECURRENCE-ID;TZID=\"(UTC+08:00) Taipei\";RANGE=THISANDFUTURE:20260713T090000",
            .. occurrence[3..^6],
            "ATTENDEE;CN=Me;PARTSTAT=ACCEPTED:mailto:me@example.com",
            .. occurrence[^5..],
        ];
        Assert.Equal(copy.Replace("END:VCALENDAR\r\n", string.Join("\r\n", expected) + "\r\nEND:VCALENDAR\r\n", StringComparison.Ordinal), result.Text);
    }

    [Fact]
    public void A_carried_zone_renamed_for_a_conflict_renames_every_zoned_line_of_the_carried_blocks()
    {
        string[] fixedZone = ["BEGIN:VTIMEZONE", "TZID:Customized Time Zone", "BEGIN:STANDARD", "DTSTART:16010101T000000", "TZOFFSETFROM:+0530", "TZOFFSETTO:+0530", "END:STANDARD", "END:VTIMEZONE"];
        string[] other = Event("other@example.org", ["DTSTART;TZID=Customized Time Zone:20260801T090000", "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:me@example.com"]);
        string copy = Text(
        [
            .. CustomizedSouthern,
            .. Event("weekly@example.org", ["DTSTART;TZID=Customized Time Zone:20260706T090000", "RRULE:FREQ=WEEKLY", "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:me@example.com"]),
            .. other,
        ]);
        string invitation = Text(
        [
            "METHOD:REQUEST",
            .. fixedZone,
            .. Event(
                "weekly@example.org",
                [
                    "DTSTART;TZID=Customized Time Zone:20260706T100000",
                    "DTEND;X-Keep=1;TZID=\"Customized Time Zone\":20260706T110000",
                    "RRULE:FREQ=WEEKLY",
                    "EXDATE;TZID=Customized Time Zone:20260713T100000,20260720T100000",
                    "RDATE;TZID=Customized Time Zone:20260725T100000",
                    "ATTENDEE;PARTSTAT=NEEDS-ACTION:urn:x-uid:me",
                ]),
        ]);

        CalendarEditResult result = CalendarResourceEditor.ReplaceWithInvitation(copy, invitation);

        Assert.Equal(CalendarEditStatus.Edited, result.Status);
        string expected = Text(
        [
            .. CustomizedSouthern,
            .. fixedZone.Select(line => line == "TZID:Customized Time Zone" ? "TZID:Customized Time Zone 1" : line),
            .. Event(
                "weekly@example.org",
                [
                    "DTSTART;TZID=Customized Time Zone 1:20260706T100000",
                    "DTEND;X-Keep=1;TZID=Customized Time Zone 1:20260706T110000",
                    "RRULE:FREQ=WEEKLY",
                    "EXDATE;TZID=Customized Time Zone 1:20260713T100000,20260720T100000",
                    "RDATE;TZID=Customized Time Zone 1:20260725T100000",
                    "ATTENDEE;PARTSTAT=NEEDS-ACTION:urn:x-uid:me",
                ]),
            .. other,
        ]);
        Assert.Equal(expected, result.Text);
    }

    /// <summary>原文的每一個邏輯行，保留它的實體行（摺行的 CRLF 與續行開頭的空白都在其中）。</summary>
    private static List<string> LogicalLines(string text)
    {
        List<string> lines = [];
        foreach (string physical in text.Split("\r\n"))
        {
            if (physical.Length > 0 && physical[0] is ' ' or '\t')
            {
                lines[^1] += "\r\n" + physical;
            }
            else
            {
                lines.Add(physical);
            }
        }

        return lines;
    }
}
