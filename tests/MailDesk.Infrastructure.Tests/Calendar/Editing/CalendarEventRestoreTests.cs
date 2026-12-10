using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Editing;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>
/// 復原與重做的快照比較：目前的內容等於動作之後的快照時寫入動作之前的快照（序號是目前的值加一）、等於動作之前的快照時早已套用、
/// 其他情形已分歧；比較時忽略序號、時間戳記、最後修改時間、摺行與順序；建立的復原是刪除、刪除的復原是重新建立。
/// </summary>
public sealed class CalendarEventRestoreTests
{
    private static (string Before, string After) Renamed()
    {
        string before = Single("SEQUENCE:4", "LOCATION:Room 1");
        CalendarEventSnapshot snapshot = Read(before, "single@example.org");
        var update = new CalendarEventUpdate("single@example.org", null, CalendarEditScope.AllOccurrences, snapshot.Fields, snapshot.Fields with { Summary = "Renamed" });
        return (before, CalendarEventEditor.Update(before, update, Context()).Text!);
    }

    [Fact]
    public void Undo_writes_the_snapshot_before_the_action_with_the_current_sequence_plus_one()
    {
        (string before, string after) = Renamed();

        CalendarApplyResult result = CalendarEventEditor.Restore(after, after, before, Context());

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        Assert.Contains("SUMMARY:Review\r\n", Readable(result.Text), StringComparison.Ordinal);
        Assert.Contains("SEQUENCE:6\r\n", result.Text!, StringComparison.Ordinal);
        Assert.Contains("DTSTAMP:" + NowStamp + "\r\n", result.Text!, StringComparison.Ordinal);
        Assert.Equal([CalendarFieldKind.Summary], result.ChangedFields);
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, CalendarEventEditor.Restore(result.Text!, after, before, Context()).Status);
    }

    [Fact]
    public void Sequence_stamps_folding_and_order_do_not_count_as_changes()
    {
        (string before, string after) = Renamed();
        string server = after
            .Replace("SEQUENCE:5", "SEQUENCE:9", StringComparison.Ordinal)
            .Replace("DTSTAMP:" + NowStamp, "DTSTAMP:20261211T000000Z", StringComparison.Ordinal)
            .Replace("LOCATION:Room 1\r\n", string.Empty, StringComparison.Ordinal)
            .Replace("SUMMARY:Renamed", "LOCATION:Room 1\r\nSUMMARY:Ren\r\n amed", StringComparison.Ordinal);

        CalendarApplyResult result = CalendarEventEditor.Restore(server, after, before, Context());

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        Assert.Contains("SEQUENCE:10\r\n", Readable(result.Text), StringComparison.Ordinal);
    }

    [Fact]
    public void A_server_changed_by_someone_else_is_diverged()
    {
        (string before, string after) = Renamed();
        string server = after.Replace("LOCATION:Room 1", "LOCATION:Their room", StringComparison.Ordinal);

        CalendarApplyResult result = CalendarEventEditor.Restore(server, after, before, Context());

        Assert.Equal(CalendarApplyStatus.Diverged, result.Status);
        Assert.Equal([CalendarFieldKind.Location], result.DivergedFields);
        Assert.Null(result.Text);
    }

    [Fact]
    public void Undoing_a_creation_deletes_and_undoing_a_deletion_creates_again()
    {
        string created = CalendarEventEditor.Create(new CalendarEventFields { Summary = "New", Start = Day(2026, 12, 24), End = Day(2026, 12, 25) }, "new@maildesk", Context()).Text!;

        CalendarApplyResult delete = CalendarEventEditor.Restore(created, created, null, Context());
        CalendarApplyResult gone = CalendarEventEditor.Restore(null, created, null, Context());
        CalendarApplyResult recreate = CalendarEventEditor.Restore(null, null, created, Context());
        CalendarApplyResult exists = CalendarEventEditor.Restore(Single(), null, created, Context());
        CalendarApplyResult same = CalendarEventEditor.Restore(created, null, created, Context());

        Assert.Equal(CalendarApplyStatus.Applied, delete.Status);
        Assert.True(delete.DeletesResource);
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, gone.Status);
        Assert.Equal(CalendarApplyStatus.Applied, recreate.Status);
        Assert.Contains("SEQUENCE:1\r\n", Readable(recreate.Text), StringComparison.Ordinal);
        Assert.Equal(CalendarApplyStatus.Diverged, exists.Status);
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, same.Status);
    }

    [Fact]
    public void Undoing_an_alarm_change_keeps_the_sequence_and_a_guest_keeps_the_organizer_version()
    {
        string before = Single("SEQUENCE:4", "BEGIN:VALARM", "ACTION:DISPLAY", "TRIGGER:-PT5M", "END:VALARM");
        string after = before.Replace("TRIGGER:-PT5M", "TRIGGER:-PT30M", StringComparison.Ordinal).Replace("DTSTAMP:20261201T010000Z", "DTSTAMP:20261205T000000Z", StringComparison.Ordinal);
        string guestBefore = before.Replace("SUMMARY:Review", "SUMMARY:Review\r\nORGANIZER:mailto:alice@example.net\r\nATTENDEE:mailto:me@example.com", StringComparison.Ordinal);
        string guestAfter = after.Replace("SUMMARY:Review", "SUMMARY:Review\r\nORGANIZER:mailto:alice@example.net\r\nATTENDEE:mailto:me@example.com", StringComparison.Ordinal).Replace("SEQUENCE:4", "SEQUENCE:5", StringComparison.Ordinal);

        CalendarApplyResult organizer = CalendarEventEditor.Restore(after, after, before, Context());
        CalendarApplyResult guest = CalendarEventEditor.Restore(guestAfter, guestAfter, guestBefore, Context());

        Assert.Contains("SEQUENCE:4\r\n", Readable(organizer.Text), StringComparison.Ordinal);
        Assert.Contains("TRIGGER:-PT5M\r\n", organizer.Text!, StringComparison.Ordinal);
        Assert.Contains("DTSTAMP:" + NowStamp, organizer.Text!, StringComparison.Ordinal);
        Assert.Equal([CalendarFieldKind.Alarms], organizer.ChangedFields);
        Assert.Contains("SEQUENCE:5\r\n", Readable(guest.Text), StringComparison.Ordinal);
        Assert.Contains("DTSTAMP:20261205T000000Z\r\n", guest.Text!, StringComparison.Ordinal);
    }

    [Fact]
    public void Undoing_an_occurrence_change_restores_only_the_changed_component()
    {
        string before = Weekly();
        CalendarTime occurrence = Zoned("America/New_York", 2026, 11, 9, 9);
        (CalendarApplyResult edited, _) = Edit(before, WeeklyUid, occurrence, CalendarEditScope.ThisOccurrence, fields => fields with { Summary = "Only once" });

        CalendarApplyResult result = CalendarEventEditor.Restore(edited.Text!, edited.Text!, before, Context());

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        AssertChanged(before, Readable(result.Text), [], []);
        Assert.Equal(CalendarApplyStatus.Unreadable, CalendarEventEditor.Restore("BEGIN:VCALENDAR\r\n", edited.Text!, before, Context()).Status);
        Assert.Equal(CalendarApplyStatus.NotAllowed, CalendarEventEditor.Restore(edited.Text!, edited.Text!, before, Context(writable: false)).Status);
    }
}
