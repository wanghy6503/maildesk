using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Editing;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingSamples;
using static MailDesk.Infrastructure.Tests.Calendar.Editing.EditingTesting;

namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>
/// 三種結果：他人改了同一個欄位是已分歧（列出欄位、不寫入）；他人改了其他欄位時寫入我的欄位並保留他人的修改；
/// 已是改成的值是早已套用（原文與序號都不變）；強制覆寫；目標不存在；以及序號與時間戳記、來賓與唯讀的限制。
/// </summary>
public sealed class CalendarEventOutcomeTests
{
    private const string Uid = "single@example.org";

    private static CalendarEventUpdate Rename(string text, Func<CalendarEventFields, CalendarEventFields>? also = null)
    {
        CalendarEventSnapshot snapshot = Read(text, Uid);
        CalendarEventFields changed = snapshot.Fields with { Summary = "Mine" };
        return new CalendarEventUpdate(Uid, null, CalendarEditScope.AllOccurrences, snapshot.Fields, also is null ? changed : also(changed));
    }

    [Fact]
    public void Someone_else_changing_the_same_field_is_diverged_and_nothing_is_written()
    {
        string text = Single("LOCATION:Room 1");
        CalendarEventUpdate update = Rename(text);
        string theirs = text.Replace("SUMMARY:Review", "SUMMARY:Theirs", StringComparison.Ordinal);

        CalendarApplyResult result = CalendarEventEditor.Update(theirs, update, Context());

        Assert.Equal(CalendarApplyStatus.Diverged, result.Status);
        Assert.Equal([CalendarFieldKind.Summary], result.DivergedFields);
        Assert.Null(result.Text);
        Assert.Empty(result.ChangedFields);
    }

    [Fact]
    public void Someone_else_changing_another_field_is_kept_while_mine_is_written()
    {
        string text = Single("LOCATION:Room 1");
        CalendarEventUpdate update = Rename(text);
        string theirs = text.Replace("LOCATION:Room 1", "LOCATION:Their room", StringComparison.Ordinal);

        CalendarApplyResult result = CalendarEventEditor.Update(theirs, update, Context());

        string output = Applied(result, update);
        AssertChanged(theirs, output, ["SUMMARY:Review", "DTSTAMP:20261201T010000Z"], ["SUMMARY:Mine", "DTSTAMP:" + NowStamp, "SEQUENCE:1"]);
        Assert.Equal("Their room", Read(output, Uid).Fields.Location);
    }

    [Fact]
    public void A_field_that_already_has_my_value_is_already_applied_without_any_change()
    {
        string text = Single("SEQUENCE:4");
        CalendarEventUpdate update = Rename(text);
        string already = text.Replace("SUMMARY:Review", "SUMMARY:Mine", StringComparison.Ordinal);

        CalendarApplyResult result = CalendarEventEditor.Update(already, update, Context());

        Assert.Equal(CalendarApplyStatus.AlreadyApplied, result.Status);
        Assert.Null(result.Text);
        Assert.Empty(result.ChangedFields);
    }

    [Fact]
    public void Only_the_fields_still_at_the_seen_value_are_written()
    {
        string text = Single("LOCATION:Room 1");
        CalendarEventUpdate update = Rename(text, fields => fields with { Location = "Room 2" });
        string half = text.Replace("SUMMARY:Review", "SUMMARY:Mine", StringComparison.Ordinal);

        CalendarApplyResult result = CalendarEventEditor.Update(half, update, Context());

        Applied(result, update);
        Assert.Equal([CalendarFieldKind.Location], result.ChangedFields);
        AssertChanged(half, result.Text!, ["LOCATION:Room 1", "DTSTAMP:20261201T010000Z"], ["LOCATION:Room 2", "DTSTAMP:" + NowStamp, "SEQUENCE:1"]);
    }

    [Fact]
    public void Overwriting_writes_my_changed_fields_and_keeps_their_other_changes()
    {
        string text = Single("LOCATION:Room 1");
        CalendarEventUpdate update = Rename(text);
        string theirs = text.Replace("SUMMARY:Review", "SUMMARY:Theirs", StringComparison.Ordinal).Replace("LOCATION:Room 1", "LOCATION:Their room", StringComparison.Ordinal);

        CalendarApplyResult result = CalendarEventEditor.Update(theirs, update, Context(force: true));

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        CalendarEventFields fields = Read(result.Text!, Uid).Fields;
        Assert.Equal("Mine", fields.Summary);
        Assert.Equal("Their room", fields.Location);
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, CalendarEventEditor.Update(result.Text!, update, Context(force: true)).Status);
    }

    [Fact]
    public void A_deleted_occurrence_or_an_event_that_is_no_longer_recurring_is_not_found_even_when_overwriting()
    {
        string text = Weekly();
        CalendarTime target = Zoned("America/New_York", 2026, 11, 9, 9);
        CalendarEventSnapshot snapshot = Read(text, WeeklyUid, target);
        var update = new CalendarEventUpdate(WeeklyUid, target, CalendarEditScope.ThisOccurrence, snapshot.Fields, snapshot.Fields with { Summary = "Mine" }, snapshot.SeriesStart);
        string excluded = text.Replace("EXDATE;TZID=America/New_York:20261012T090000", "EXDATE;TZID=America/New_York:20261012T090000,20261109T090000", StringComparison.Ordinal);
        string single = text.Replace("RRULE:FREQ=WEEKLY;BYDAY=MO;UNTIL=20261231T235959Z\r\n", string.Empty, StringComparison.Ordinal);

        Assert.Equal(CalendarApplyStatus.NotFound, CalendarEventEditor.Update(excluded, update, Context()).Status);
        Assert.Equal(CalendarApplyStatus.NotFound, CalendarEventEditor.Update(excluded, update, Context(force: true)).Status);
        Assert.Equal(CalendarApplyStatus.NotFound, CalendarEventEditor.Update(single, update, Context()).Status);
        Assert.Equal(CalendarApplyStatus.NotFound, CalendarEventEditor.Update(text, update with { Uid = "gone@example.org" }, Context()).Status);
    }

    [Fact]
    public void Someone_else_changing_the_guests_while_I_change_them_is_diverged()
    {
        string text = Single([.. Meeting]);
        CalendarEventSnapshot snapshot = Read(text, Uid);
        var update = new CalendarEventUpdate(Uid, null, CalendarEditScope.AllOccurrences, snapshot.Fields, snapshot.Fields with { Guests = [] });
        string theirs = text.Replace("END:VEVENT", "ATTENDEE:mailto:eve@example.net\r\nEND:VEVENT", StringComparison.Ordinal);

        CalendarApplyResult result = CalendarEventEditor.Update(theirs, update, Context());

        Assert.Equal(CalendarApplyStatus.Diverged, result.Status);
        Assert.Equal([CalendarFieldKind.Guests], result.DivergedFields);
    }

    [Fact]
    public void Overwriting_the_guests_makes_them_exactly_my_list_even_after_someone_else_added_one()
    {
        string text = Single([.. Meeting, "ATTENDEE;CUTYPE=ROOM:urn:x-uid:room"]);
        CalendarEventSnapshot snapshot = Read(text, Uid);
        var update = new CalendarEventUpdate(Uid, null, CalendarEditScope.AllOccurrences, snapshot.Fields, snapshot.Fields with { Guests = [] });
        string theirs = text.Replace("END:VEVENT", "ATTENDEE:mailto:eve@example.net\r\nEND:VEVENT", StringComparison.Ordinal);

        CalendarApplyResult result = CalendarEventEditor.Update(theirs, update, Context(force: true));

        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        Assert.Empty(Read(result.Text!, Uid).Fields.Guests);
        Assert.Contains("ATTENDEE;CUTYPE=ROOM:urn:x-uid:room", result.Text!, StringComparison.Ordinal);
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, CalendarEventEditor.Update(result.Text!, update, Context(force: true)).Status);
    }

    [Fact]
    public void Removing_every_guest_removes_the_organizer_and_my_attendee_but_keeps_other_attendees()
    {
        string text = Single([.. Meeting, "ATTENDEE;CUTYPE=ROOM:urn:x-uid:room"]);
        CalendarEventSnapshot snapshot = Read(text, Uid);
        var update = new CalendarEventUpdate(Uid, null, CalendarEditScope.AllOccurrences, snapshot.Fields, snapshot.Fields with { Guests = [] });
        string plain = Single([.. Meeting]);
        CalendarEventSnapshot plainSnapshot = Read(plain, Uid);
        var plainUpdate = new CalendarEventUpdate(Uid, null, CalendarEditScope.AllOccurrences, plainSnapshot.Fields, plainSnapshot.Fields with { Guests = [] });

        string withRoom = Applied(CalendarEventEditor.Update(text, update, Context()), update);
        string alone = Applied(CalendarEventEditor.Update(plain, plainUpdate, Context()), plainUpdate);

        Assert.Contains("ORGANIZER;CN=Me:mailto:me@example.com", withRoom, StringComparison.Ordinal);
        Assert.Contains("ATTENDEE;CUTYPE=ROOM:urn:x-uid:room", withRoom, StringComparison.Ordinal);
        Assert.DoesNotContain("bob@example.net", withRoom, StringComparison.Ordinal);
        Assert.DoesNotContain("ORGANIZER", alone, StringComparison.Ordinal);
        Assert.DoesNotContain("ATTENDEE", alone, StringComparison.Ordinal);
    }

    [Fact]
    public void Seen_and_changed_being_the_same_is_already_applied()
    {
        CalendarEventSnapshot snapshot = Read(Single(), Uid);

        CalendarApplyResult result = CalendarEventEditor.Update(Single(), new CalendarEventUpdate(Uid, null, CalendarEditScope.AllOccurrences, snapshot.Fields, snapshot.Fields with { Guests = [] }), Context());

        Assert.Equal(CalendarApplyStatus.AlreadyApplied, result.Status);
    }

    [Fact]
    public void An_unreadable_text_is_unreadable()
    {
        CalendarEventSnapshot snapshot = Read(Single(), Uid);
        var update = new CalendarEventUpdate(Uid, null, CalendarEditScope.AllOccurrences, snapshot.Fields, snapshot.Fields with { Summary = "Mine" });

        Assert.Equal(CalendarApplyStatus.Unreadable, CalendarEventEditor.Update("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\n", update, Context()).Status);
        Assert.Equal(CalendarApplyStatus.Unreadable, CalendarEventEditor.Update(Single().Replace("20261215T140000", "2026-12-15", StringComparison.Ordinal), update, Context()).Status);
    }

    [Fact]
    public void Changes_by_the_organizer_set_the_sequence_stamp_and_last_modified()
    {
        string text = Single("SEQUENCE:7", "LAST-MODIFIED:20261201T010000Z", "BEGIN:VALARM", "ACTION:DISPLAY", "TRIGGER:-PT5M", "END:VALARM");
        CalendarEventSnapshot snapshot = Read(text, Uid);
        var visible = new CalendarEventUpdate(Uid, null, CalendarEditScope.AllOccurrences, snapshot.Fields, snapshot.Fields with { Location = "Here" });
        var alarms = new CalendarEventUpdate(Uid, null, CalendarEditScope.AllOccurrences, snapshot.Fields, snapshot.Fields with { Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-15))] });

        string located = Applied(CalendarEventEditor.Update(text, visible, Context()), visible);
        string reminded = Applied(CalendarEventEditor.Update(text, alarms, Context()), alarms);

        AssertChanged(text, located, ["SEQUENCE:7", "DTSTAMP:20261201T010000Z", "LAST-MODIFIED:20261201T010000Z"], ["LOCATION:Here", "SEQUENCE:8", "DTSTAMP:" + NowStamp, "LAST-MODIFIED:" + NowStamp]);
        AssertChanged(text, reminded, ["TRIGGER:-PT5M", "DTSTAMP:20261201T010000Z", "LAST-MODIFIED:20261201T010000Z"], ["TRIGGER:-PT15M", "DESCRIPTION:Reminder", "DTSTAMP:" + NowStamp, "LAST-MODIFIED:" + NowStamp]);
    }

    [Fact]
    public void A_guest_changes_only_alarms_and_transparency_without_touching_the_organizer_version()
    {
        string text = Weekly().Replace("ORGANIZER;CN=Me:mailto:me@example.com", "ORGANIZER;CN=Alice:mailto:alice@example.net", StringComparison.Ordinal);
        CalendarTime occurrence = Zoned("America/New_York", 2026, 11, 9, 9);

        (CalendarApplyResult alarms, CalendarEventUpdate alarmsUpdate) = Edit(text, WeeklyUid, occurrence, CalendarEditScope.AllOccurrences, fields => fields with { Alarms = [] });
        (CalendarApplyResult free, CalendarEventUpdate freeUpdate) = Edit(text, WeeklyUid, occurrence, CalendarEditScope.ThisOccurrence, fields => fields with { Transparency = CalendarTransparency.Free });
        (CalendarApplyResult title, _) = Edit(text, WeeklyUid, occurrence, CalendarEditScope.AllOccurrences, fields => fields with { Summary = "Mine" });
        (CalendarApplyResult time, _) = Edit(text, WeeklyUid, occurrence, CalendarEditScope.ThisOccurrence, fields => fields with { Start = Zoned("America/New_York", 2026, 11, 9, 10), End = Zoned("America/New_York", 2026, 11, 9, 11) });

        Assert.Equal(CalendarEventRole.Guest, Read(text, WeeklyUid, occurrence).Role);
        AssertChanged(text, Applied(alarms, alarmsUpdate), ["BEGIN:VALARM", "ACTION:DISPLAY", "DESCRIPTION:Reminder", TenMinutes, "END:VALARM"], []);
        (List<string> removed, List<string> added) = Diff(text, Applied(free, freeUpdate));
        Assert.Empty(removed);
        Assert.Contains("TRANSP:TRANSPARENT", added);
        Assert.Contains("DTSTAMP:20261201T010000Z", added);
        Assert.Contains("SEQUENCE:2", added);
        Assert.DoesNotContain("DTSTAMP:" + NowStamp, added);
        Assert.Equal(CalendarApplyStatus.NotAllowed, title.Status);
        Assert.Equal(CalendarApplyStatus.NotAllowed, time.Status);
    }

    [Fact]
    public void Nothing_is_written_to_a_read_only_calendar_or_an_event_I_do_not_attend()
    {
        string text = Single();
        string foreign = Single("ORGANIZER:mailto:alice@example.net", "ATTENDEE:mailto:carol@example.net");
        CalendarEventSnapshot snapshot = Read(text, Uid);
        var update = new CalendarEventUpdate(Uid, null, CalendarEditScope.AllOccurrences, snapshot.Fields, snapshot.Fields with { Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-5))] });

        Assert.Equal(CalendarApplyStatus.NotAllowed, CalendarEventEditor.Update(text, update, Context(writable: false)).Status);
        Assert.Equal(CalendarApplyStatus.NotAllowed, CalendarEventEditor.Update(foreign, update, Context()).Status);
    }

    [Fact]
    public void Unrepresentable_rules_and_alarms_cannot_be_changed_but_other_fields_keep_them_verbatim()
    {
        string[] alarm = ["BEGIN:VALARM", "ACTION:EMAIL", "TRIGGER;RELATED=END:-PT5M", "ATTENDEE:mailto:me@example.com", "SUMMARY:Mail", "DESCRIPTION:Mail me", "END:VALARM"];
        string text = Single(["RRULE:FREQ=MONTHLY;BYDAY=MO,TU;BYSETPOS=-1", .. alarm]);
        CalendarTime occurrence = At("2026-12-15T14:00:00+08:00");
        CalendarEventSnapshot snapshot = Read(text, Uid, occurrence);

        CalendarApplyResult rule = CalendarEventEditor.Update(text, new CalendarEventUpdate(Uid, occurrence, CalendarEditScope.AllOccurrences, snapshot.Fields, snapshot.Fields with { Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Monthly } }, snapshot.SeriesStart), Context());
        CalendarApplyResult alarms = CalendarEventEditor.Update(text, new CalendarEventUpdate(Uid, occurrence, CalendarEditScope.AllOccurrences, snapshot.Fields, snapshot.Fields with { Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-5))] }, snapshot.SeriesStart), Context());
        (CalendarApplyResult renamed, CalendarEventUpdate update) = Edit(text, Uid, occurrence, CalendarEditScope.AllOccurrences, fields => fields with { Summary = "Renamed", Start = Zoned("Asia/Taipei", 2026, 12, 15, 15), End = Zoned("Asia/Taipei", 2026, 12, 15, 16) });

        Assert.Equal(CalendarApplyStatus.NotAllowed, rule.Status);
        Assert.Equal(CalendarApplyStatus.NotAllowed, alarms.Status);
        string output = Applied(renamed, update);
        Assert.Contains("\r\nRRULE:FREQ=MONTHLY;BYDAY=MO,TU;BYSETPOS=-1\r\n", output, StringComparison.Ordinal);
        Assert.Contains("\r\n" + string.Join("\r\n", alarm) + "\r\n", output, StringComparison.Ordinal);
    }
}
