using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Dav;
using MailDesk.Integration.Tests.Dav;
using MailDesk.ProtocolTesting.Dav;

namespace MailDesk.Integration.Tests.Calendar;

/// <summary>
/// 事件的編輯對真實的 CalDAV 伺服器（Radicale）：建立、修改（只有這一次、所有的發生、這一次及之後）、刪除（只有這一次、這一次及之後、整個事件）、
/// 移除被取消的事件（來賓的副本），以及復原與重做（包括分割的兩步）之後，伺服器上的每個資源與本機保存的原文與版本一致
/// （比較時忽略序號、時間戳記、產品識別、摺行與順序）；另一個用戶端（直接對伺服器寫入）先修改同一個欄位時不覆寫，修改其他欄位時兩邊都保留。
/// </summary>
[Collection(RadicaleCollectionDefinition.Name)]
public sealed class CalendarEditingRadicaleTests(RadicaleFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    private RadicaleServer Server => fixture.Server;

    [Fact]
    public async Task Created_edited_and_deleted_events_leave_the_server_matching_this_computer()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        await environment.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await environment.Editing.GetWritableCalendarsAsync(_cancellationToken));

        CalendarEventEditResult created = await environment.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, NewFields("Planning")), _cancellationToken);
        await SyncAsync(environment);
        Uri resource = Assert.Single(await environment.ListAsync(work));
        await AssertMatchesServerAsync(environment, work);

        EditableCalendarEvent target = await LoadAsync(environment, created.Resource!.Value);
        await environment.Editing.UpdateAsync(Update(target, fields => fields with { Summary = "Planning (moved)", Start = Shift(fields.Start, 1), End = Shift(fields.End, 1) }), _cancellationToken);
        await SyncAsync(environment);
        await AssertMatchesServerAsync(environment, work);
        Assert.Equal(["SUMMARY:Planning (moved)"], CalendarFiles.Lines((await environment.GetAsync(resource)).Content!, "SUMMARY:"));

        EditableCalendarEvent moved = await LoadAsync(environment, created.Resource.Value);
        await environment.Editing.DeleteAsync(new CalendarDeleteRequest(moved.Resource, null, CalendarEditScope.AllOccurrences, moved.Fields), _cancellationToken);
        await SyncAsync(environment);

        Assert.Empty(await environment.ListAsync(work));
        Assert.Empty(await environment.QueryAsync<long>("SELECT id FROM calendar_resource"));
    }

    [Fact]
    public async Task Edits_to_this_occurrence_to_all_occurrences_and_to_this_and_following_leave_the_server_matching_this_computer()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        await Server.PutAsync(environment.Dav, new Uri(work, "weekly.ics"), Weekly("weekly", "Standup"), "text/calendar", _cancellationToken);
        await environment.EnableAndSyncAsync();
        CalendarResourceId series = await ResourceAsync(environment, "weekly.ics");

        EditableCalendarEvent second = await LoadAsync(environment, series, At("2026-12-14T09:00:00Z"));
        await environment.Editing.UpdateAsync(Update(second, fields => fields with { Summary = "Standup (only once)" }, CalendarEditScope.ThisOccurrence), _cancellationToken);
        await SyncAsync(environment);
        await AssertMatchesServerAsync(environment, work);
        string afterOne = (await environment.GetAsync(new Uri(work, "weekly.ics"))).Content!;
        Assert.Equal(["RECURRENCE-ID:20261214T090000Z"], CalendarFiles.Lines(afterOne, "RECURRENCE-ID"));

        // 從第三次以所有的發生改地點並晚一小時：系列與沒有移動過的例外一起平移
        EditableCalendarEvent third = await LoadAsync(environment, series, At("2026-12-21T09:00:00Z"));
        CalendarEventEditResult moved = await environment.Editing.UpdateAsync(
            Update(third, fields => fields with { Location = "Room 4", Start = Shift(fields.Start, 1), End = Shift(fields.End, 1) }, CalendarEditScope.AllOccurrences),
            _cancellationToken);
        Assert.Equal(CalendarEditOutcome.Queued, moved.Outcome);
        await SyncAsync(environment);
        await AssertMatchesServerAsync(environment, work);
        string afterAll = (await environment.GetAsync(new Uri(work, "weekly.ics"))).Content!;
        Assert.Equal(2, CalendarFiles.Lines(afterAll, "LOCATION:Room 4").Count);
        Assert.Equal(["DTSTART:20261207T100000Z", "DTSTART:20261214T100000Z"], CalendarFiles.Lines(afterAll, "DTSTART"));
        Assert.Equal(["RECURRENCE-ID:20261214T100000Z"], CalendarFiles.Lines(afterAll, "RECURRENCE-ID"));

        EditableCalendarEvent fourth = await LoadAsync(environment, series, At("2026-12-28T10:00:00Z"));
        await environment.Editing.UpdateAsync(Update(fourth, fields => fields with { Summary = "Standup (new)" }, CalendarEditScope.ThisAndFollowing), _cancellationToken);
        await SyncAsync(environment);

        await AssertMatchesServerAsync(environment, work);
        Assert.Equal(2, (await environment.ListAsync(work)).Count);
        Assert.Equal(["RRULE:FREQ=WEEKLY;UNTIL=20261228T095959Z"], CalendarFiles.Lines((await environment.GetAsync(new Uri(work, "weekly.ics"))).Content!, "RRULE"));
    }

    [Fact]
    public async Task Deleting_this_occurrence_this_and_following_and_everything_leaves_the_server_matching_this_computer()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        await Server.PutAsync(environment.Dav, new Uri(work, "weekly.ics"), Weekly("weekly", "Standup"), "text/calendar", _cancellationToken);
        await environment.EnableAndSyncAsync();
        CalendarResourceId series = await ResourceAsync(environment, "weekly.ics");

        EditableCalendarEvent second = await LoadAsync(environment, series, At("2026-12-14T09:00:00Z"));
        await environment.Editing.DeleteAsync(new CalendarDeleteRequest(series, second.Occurrence, CalendarEditScope.ThisOccurrence, second.Fields), _cancellationToken);
        await SyncAsync(environment);
        await AssertMatchesServerAsync(environment, work);
        Assert.Equal(["EXDATE:20261214T090000Z"], CalendarFiles.Lines((await environment.GetAsync(new Uri(work, "weekly.ics"))).Content!, "EXDATE"));

        EditableCalendarEvent third = await LoadAsync(environment, series, At("2026-12-21T09:00:00Z"));
        await environment.Editing.DeleteAsync(new CalendarDeleteRequest(series, third.Occurrence, CalendarEditScope.ThisAndFollowing, third.Fields), _cancellationToken);
        await SyncAsync(environment);
        await AssertMatchesServerAsync(environment, work);
        Assert.Equal(["RRULE:FREQ=WEEKLY;UNTIL=20261221T085959Z"], CalendarFiles.Lines((await environment.GetAsync(new Uri(work, "weekly.ics"))).Content!, "RRULE"));

        EditableCalendarEvent first = await LoadAsync(environment, series, At("2026-12-07T09:00:00Z"));
        await environment.Editing.DeleteAsync(new CalendarDeleteRequest(series, first.Occurrence, CalendarEditScope.AllOccurrences, first.Fields), _cancellationToken);
        await SyncAsync(environment);

        Assert.Empty(await environment.ListAsync(work));
        Assert.Empty(await environment.QueryAsync<long>("SELECT id FROM calendar_resource"));
    }

    [Fact]
    public async Task Undo_and_redo_of_creating_editing_deleting_and_splitting_leave_the_server_matching_this_computer()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        await Server.PutAsync(environment.Dav, new Uri(work, "weekly.ics"), Weekly("weekly", "Standup"), "text/calendar", _cancellationToken);
        await environment.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await environment.Editing.GetWritableCalendarsAsync(_cancellationToken));
        CalendarResourceId series = await ResourceAsync(environment, "weekly.ics");

        // 建立：復原刪除它，重做以原來的網址重新建立
        CalendarEventEditResult created = await environment.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, NewFields("Planning")), _cancellationToken);
        await SyncAsync(environment);
        Assert.Equal(2, (await environment.ListAsync(work)).Count);
        await environment.Editing.UndoAsync(created.UndoEntry, _cancellationToken);
        await SyncAsync(environment);
        Assert.Single(await environment.ListAsync(work));
        await environment.Editing.RedoAsync(_cancellationToken);
        await SyncAsync(environment);
        Assert.Equal(2, (await environment.ListAsync(work)).Count);
        await AssertMatchesServerAsync(environment, work);

        // 修改：復原寫回原本的內容（序號是伺服器目前的值加一），重做再寫回修改
        EditableCalendarEvent first = await LoadAsync(environment, series, At("2026-12-07T09:00:00Z"));
        CalendarEventEditResult edited = await environment.Editing.UpdateAsync(Update(first, fields => fields with { Summary = "Daily sync" }), _cancellationToken);
        await SyncAsync(environment);
        await environment.Editing.UndoAsync(edited.UndoEntry, _cancellationToken);
        await SyncAsync(environment);
        await AssertMatchesServerAsync(environment, work);
        Assert.Equal(["SUMMARY:Standup"], CalendarFiles.Lines((await environment.GetAsync(new Uri(work, "weekly.ics"))).Content!, "SUMMARY:"));
        await environment.Editing.RedoAsync(_cancellationToken);
        await SyncAsync(environment);
        await AssertMatchesServerAsync(environment, work);
        Assert.Equal(["SUMMARY:Daily sync"], CalendarFiles.Lines((await environment.GetAsync(new Uri(work, "weekly.ics"))).Content!, "SUMMARY:"));

        // 分割：復原恢復原系列並刪除剩下的部分
        EditableCalendarEvent third = await LoadAsync(environment, series, At("2026-12-21T09:00:00Z"));
        CalendarEventEditResult split = await environment.Editing.UpdateAsync(Update(third, fields => fields with { Location = "Room 8" }, CalendarEditScope.ThisAndFollowing), _cancellationToken);
        await SyncAsync(environment);
        Assert.Equal(3, (await environment.ListAsync(work)).Count);
        await environment.Editing.UndoAsync(split.UndoEntry, _cancellationToken);
        await SyncAsync(environment);
        await AssertMatchesServerAsync(environment, work);
        Assert.Equal(2, (await environment.ListAsync(work)).Count);
        Assert.Equal(["RRULE:FREQ=WEEKLY;COUNT=4"], CalendarFiles.Lines((await environment.GetAsync(new Uri(work, "weekly.ics"))).Content!, "RRULE"));

        // 刪除：復原以原來的網址重新建立
        EditableCalendarEvent again = await LoadAsync(environment, series, At("2026-12-07T09:00:00Z"));
        CalendarEventEditResult deleted = await environment.Editing.DeleteAsync(new CalendarDeleteRequest(series, again.Occurrence, CalendarEditScope.AllOccurrences, again.Fields), _cancellationToken);
        await SyncAsync(environment);
        Assert.Single(await environment.ListAsync(work));
        await environment.Editing.UndoAsync(deleted.UndoEntry, _cancellationToken);
        await SyncAsync(environment);
        await AssertMatchesServerAsync(environment, work);
        Assert.Contains(await environment.ListAsync(work), href => href.AbsolutePath.EndsWith("/weekly.ics", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Undoing_and_redoing_a_split_leave_the_server_matching_this_computer()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        await Server.PutAsync(environment.Dav, new Uri(work, "weekly.ics"), Weekly("weekly", "Standup"), "text/calendar", _cancellationToken);
        await environment.EnableAndSyncAsync();
        EditableCalendarEvent third = await LoadAsync(environment, await ResourceAsync(environment, "weekly.ics"), At("2026-12-21T09:00:00Z"));
        CalendarEventEditResult split = await environment.Editing.UpdateAsync(Update(third, fields => fields with { Summary = "Standup (new)" }, CalendarEditScope.ThisAndFollowing), _cancellationToken);
        await SyncAsync(environment);
        Assert.Equal(2, (await environment.ListAsync(work)).Count);

        // 復原：先恢復原系列、再刪除剩下的部分；重做：先建立剩下的部分、再截止原系列
        await environment.Editing.UndoAsync(split.UndoEntry, _cancellationToken);
        await SyncAsync(environment);
        await AssertMatchesServerAsync(environment, work);
        Assert.Single(await environment.ListAsync(work));
        Assert.Equal(["RRULE:FREQ=WEEKLY;COUNT=4"], CalendarFiles.Lines((await environment.GetAsync(new Uri(work, "weekly.ics"))).Content!, "RRULE"));

        Assert.Equal(CalendarEditOutcome.Queued, (await environment.Editing.RedoAsync(_cancellationToken))?.Outcome);
        await SyncAsync(environment);
        await AssertMatchesServerAsync(environment, work);
        Assert.Equal(2, (await environment.ListAsync(work)).Count);
        Assert.Equal(["RRULE:FREQ=WEEKLY;UNTIL=20261221T085959Z"], CalendarFiles.Lines((await environment.GetAsync(new Uri(work, "weekly.ics"))).Content!, "RRULE"));
    }

    [Fact]
    public async Task Removing_a_cancelled_occurrence_and_a_cancelled_event_leaves_the_server_matching_this_computer()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        await Server.PutAsync(environment.Dav, new Uri(work, "series.ics"), Invited("series", "Review", environment.Me, "RRULE:FREQ=WEEKLY;COUNT=4\r\n"), "text/calendar", _cancellationToken);
        await Server.PutAsync(environment.Dav, new Uri(work, "single.ics"), Invited("single", "Lunch", environment.Me, string.Empty), "text/calendar", _cancellationToken);
        await environment.EnableAndSyncAsync();

        // 來賓移除被取消的一次：加上排除，不改序號與時間戳記
        CalendarEventEditResult occurrence = await environment.Editing.RemoveCancelledAsync(await ResourceAsync(environment, "series.ics"), At("2026-12-14T09:00:00Z"), _cancellationToken);
        Assert.Equal(CalendarEditOutcome.Queued, occurrence.Outcome);
        await SyncAsync(environment);
        await AssertMatchesServerAsync(environment, work);
        string series = (await environment.GetAsync(new Uri(work, "series.ics"))).Content!;
        Assert.Equal(["EXDATE:20261214T090000Z"], CalendarFiles.Lines(series, "EXDATE"));
        Assert.Equal(["SEQUENCE:2"], CalendarFiles.Lines(series, "SEQUENCE:"));
        Assert.Equal(["DTSTAMP:20261201T000000Z"], CalendarFiles.Lines(series, "DTSTAMP:"));

        // 整個事件被取消：刪除我的副本；復原以原來的網址重新建立
        CalendarEventEditResult whole = await environment.Editing.RemoveCancelledAsync(await ResourceAsync(environment, "single.ics"), null, _cancellationToken);
        Assert.Equal(CalendarEditOutcome.Queued, whole.Outcome);
        await SyncAsync(environment);
        await AssertMatchesServerAsync(environment, work);
        Assert.Single(await environment.ListAsync(work));

        await environment.Editing.UndoAsync(whole.UndoEntry, _cancellationToken);
        await SyncAsync(environment);
        await AssertMatchesServerAsync(environment, work);
        Assert.Contains(await environment.ListAsync(work), href => href.AbsolutePath.EndsWith("/single.ics", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Another_client_changing_the_same_field_first_is_not_overwritten_and_its_other_changes_are_kept()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        await Server.PutAsync(environment.Dav, new Uri(work, "same.ics"), Personal("same", "Planning", "Room 1"), "text/calendar", _cancellationToken);
        await Server.PutAsync(environment.Dav, new Uri(work, "other.ics"), Personal("other", "Review", "Room 1"), "text/calendar", _cancellationToken);
        await environment.EnableAndSyncAsync();
        EditableCalendarEvent same = await LoadAsync(environment, await ResourceAsync(environment, "same.ics"));
        EditableCalendarEvent other = await LoadAsync(environment, await ResourceAsync(environment, "other.ics"));
        await environment.Editing.UpdateAsync(Update(same, fields => fields with { Summary = "Mine" }), _cancellationToken);
        await environment.Editing.UpdateAsync(Update(other, fields => fields with { Summary = "Mine too" }), _cancellationToken);

        // 另一個用戶端在送出之前：一個改了同一個欄位（標題），另一個改了其他欄位（地點）
        await Server.PutAsync(environment.Dav, new Uri(work, "same.ics"), Personal("same", "Theirs", "Room 1"), "text/calendar", _cancellationToken);
        await Server.PutAsync(environment.Dav, new Uri(work, "other.ics"), Personal("other", "Review", "Room 9"), "text/calendar", _cancellationToken);
        await SyncAsync(environment, expectProblems: true);

        string sameOnServer = (await environment.GetAsync(new Uri(work, "same.ics"))).Content!;
        Assert.Equal(["SUMMARY:Theirs"], CalendarFiles.Lines(sameOnServer, "SUMMARY:"));
        CalendarWriteProblem problem = Assert.Single(await environment.Writes.GetProblemsAsync(_cancellationToken));
        Assert.Equal((CalendarWriteProblemReason.Diverged, CalendarEditableField.Summary), (problem.Reason, Assert.Single(problem.DivergedFields)));

        string otherOnServer = (await environment.GetAsync(new Uri(work, "other.ics"))).Content!;
        Assert.Equal(["SUMMARY:Mine too"], CalendarFiles.Lines(otherOnServer, "SUMMARY:"));
        Assert.Equal(["LOCATION:Room 9"], CalendarFiles.Lines(otherOnServer, "LOCATION:"));
        await AssertMatchesServerAsync(environment, work, pending: 0);
    }

    [Fact]
    public async Task Content_stored_by_the_server_compares_equal_to_what_was_sent()
    {
        await using CalendarRadicaleEnvironment environment = await CalendarRadicaleEnvironment.CreateAsync(Server);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", _cancellationToken);
        await environment.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await environment.Editing.GetWritableCalendarsAsync(_cancellationToken));
        await environment.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, NewFields("Planning") with { Description = "A long description, with commas; and a\nsecond line that goes well past the seventy-five octet limit of one line" }), _cancellationToken);
        await SyncAsync(environment);

        string sent = Assert.Single(await environment.QueryAsync<string>("SELECT content FROM calendar_resource"));
        string stored = (await environment.GetAsync(Assert.Single(await environment.ListAsync(work)))).Content!;

        // 伺服器重新排列或改寫格式時，復原的比較仍然認得是同一份內容
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, CalendarEventEditor.Restore(stored, sent, sent, Context(environment)).Status);
    }

    /// <summary>同步並送出；之後沒有待送出的意圖（預期有需要處理的除外）。</summary>
    private async Task SyncAsync(CalendarRadicaleEnvironment environment, bool expectProblems = false)
    {
        CalendarSyncStatus status = await environment.Sync.RunOnceAsync(environment.Account, _cancellationToken);
        Assert.Equal(CalendarSyncState.Idle, status.State);
        Assert.Empty(await environment.QueryAsync<long>("SELECT id FROM calendar_change WHERE state = 'pending'"));
        if (!expectProblems)
        {
            Assert.Empty(await environment.Writes.GetProblemsAsync(_cancellationToken));
        }
    }

    /// <summary>
    /// 伺服器上的資源與本機一一對應：同樣的網址、同樣的版本，內容與本機保存的原文相同（忽略序號、時間戳記、產品識別、摺行與順序）。
    /// </summary>
    private static async Task AssertMatchesServerAsync(CalendarRadicaleEnvironment environment, Uri calendar, int pending = 0)
    {
        List<LocalRow> local = await environment.QueryAsync<LocalRow>("SELECT href AS Href, etag AS ETag, content AS Content FROM calendar_resource WHERE local_deleted = 0 ORDER BY href");
        IReadOnlyList<Uri> listed = await environment.ListAsync(calendar);
        Assert.Equal(listed.Select(href => href.AbsoluteUri).Order(StringComparer.Ordinal), local.Select(row => row.Href).Order(StringComparer.Ordinal));
        foreach (LocalRow row in local)
        {
            DavResourceResult server = await environment.GetAsync(new Uri(row.Href));
            Assert.Equal(DavResourceOutcome.Succeeded, server.Outcome);
            Assert.Equal(server.ETag, row.ETag);
            Assert.Equal(CalendarApplyStatus.AlreadyApplied, CalendarEventEditor.Restore(server.Content, row.Content, row.Content, Context(environment)).Status);
        }

        Assert.Equal(pending, (await environment.QueryAsync<long>("SELECT id FROM calendar_change WHERE state = 'pending'")).Count);
    }

    private static CalendarEditContext Context(CalendarRadicaleEnvironment environment) => new([environment.Me], null, DateTimeOffset.UtcNow, CalendarWritable: true);

    private async Task<EditableCalendarEvent> LoadAsync(CalendarRadicaleEnvironment environment, CalendarResourceId resource, CalendarTime? occurrence = null) =>
        await environment.Editing.LoadAsync(resource, occurrence, _cancellationToken) ?? throw new InvalidOperationException("The event was not loaded.");

    private static async Task<CalendarResourceId> ResourceAsync(CalendarRadicaleEnvironment environment, string name) =>
        new(Assert.Single(await environment.QueryAsync<long>("SELECT id FROM calendar_resource WHERE href LIKE @Pattern", new { Pattern = "%/" + name })));

    private static CalendarUpdateRequest Update(EditableCalendarEvent target, Func<CalendarEventFields, CalendarEventFields> change, CalendarEditScope scope = CalendarEditScope.AllOccurrences) =>
        new(target.Resource, target.Occurrence, scope, target.Fields, change(target.Fields));

    private static CalendarTime Shift(CalendarTime time, int hours) => CalendarTime.At(time.Instant!.Value.AddHours(hours));

    private static CalendarTime At(string value) => CalendarTime.At(DateTimeOffset.Parse(value, CultureInfo.InvariantCulture));

    private static CalendarEventFields NewFields(string summary) => new()
    {
        Summary = summary,
        Location = "Room 9",
        Start = CalendarTime.At(new DateTimeOffset(2026, 12, 11, 14, 0, 0, TimeSpan.FromHours(8))),
        End = CalendarTime.At(new DateTimeOffset(2026, 12, 11, 15, 0, 0, TimeSpan.FromHours(8))),
        TimeZone = "Asia/Taipei",
        Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-10))],
    };

    /// <summary>沒有主辦人的個人事件（我是主辦人）。</summary>
    private static string Personal(string uid, string summary, string location) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Other//Client//EN\r\nBEGIN:VEVENT\r\nUID:" + uid
        + "\r\nDTSTAMP:20261201T000000Z\r\nSEQUENCE:0\r\nDTSTART:20261210T090000Z\r\nDTEND:20261210T100000Z\r\nSUMMARY:" + summary
        + "\r\nLOCATION:" + location + "\r\nX-OTHER-CLIENT;KEEP=yes:keep me\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    /// <summary>我是來賓的事件（主辦人是別人）：2026-12-07 09:00（UTC）開始，<paramref name="rule"/> 是重複規則的一行（沒有時是單一事件）。</summary>
    private static string Invited(string uid, string summary, string me, string rule) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Other//Client//EN\r\nBEGIN:VEVENT\r\nUID:" + uid
        + "\r\nDTSTAMP:20261201T000000Z\r\nSEQUENCE:2\r\nDTSTART:20261207T090000Z\r\nDTEND:20261207T100000Z\r\n" + rule + "SUMMARY:" + summary
        + "\r\nORGANIZER:mailto:boss@example.org\r\nATTENDEE;PARTSTAT=ACCEPTED:mailto:" + me + "\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    /// <summary>每週一 09:00（UTC）的系列，從 2026-12-07 起共 4 次，沒有主辦人。</summary>
    private static string Weekly(string uid, string summary) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Other//Client//EN\r\nBEGIN:VEVENT\r\nUID:" + uid
        + "\r\nDTSTAMP:20261201T000000Z\r\nSEQUENCE:0\r\nDTSTART:20261207T090000Z\r\nDTEND:20261207T100000Z\r\nRRULE:FREQ=WEEKLY;COUNT=4\r\nSUMMARY:" + summary
        + "\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    private sealed record LocalRow(string Href, string? ETag, string? Content);
}
