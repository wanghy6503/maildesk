using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Calendar.Sync;

namespace MailDesk.Infrastructure.Tests.Calendar.Storage;

/// <summary>
/// 行事曆的儲存：一個資源一列、事件元件與原文一起取代；範圍查詢以系列跨度篩選；待送出的回覆在伺服器的新版本上重新投影；
/// 帳號移除時行事曆、資源、事件元件與意圖一起刪除，同步也停止。
/// </summary>
public sealed class CalendarStoreTests
{
    private static readonly CalendarWindow December = new(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_overlap_query_filters_by_series_span_and_leaves_out_unreadable_resources()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        FakeCalendar home = server.AddCalendar("home");
        server.Put(work, "inside.ics", CalendarTesting.Event("inside", "Inside"));
        server.Put(work, "before.ics", CalendarTesting.Event("before", "Before", start: "20251210T090000Z", end: "20251210T100000Z"));
        server.Put(work, "weekly.ics", CalendarTesting.Weekly("weekly", "Weekly"));
        server.Put(work, "broken.ics", "BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n");
        server.Put(home, "other.ics", CalendarTesting.Event("other", "Other"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        CalendarId workId = (await fixture.Directory.GetCalendarsAsync(_cancellationToken)).Single(calendar => calendar.Name == "work").Id;

        IReadOnlyList<CalendarResourceSnapshot> found = await fixture.Store.GetOverlappingAsync(December, [workId], _cancellationToken);

        Assert.Equal(["inside", "weekly"], found.Select(snapshot => Uid(snapshot.Text)).Order());
        Assert.All(found, snapshot =>
        {
            Assert.Equal(workId, snapshot.Calendar);
            Assert.Equal(fixture.Account, snapshot.Account);
            Assert.Equal([CalendarTesting.Me], snapshot.MyAddresses);
            Assert.False(snapshot.HasUnsyncedChange);
        });
        Assert.Empty(await fixture.Store.GetOverlappingAsync(December, [], _cancellationToken));
    }

    [Fact]
    public async Task A_changed_resource_replaces_all_of_its_event_components_in_its_single_row()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        const string exception = "BEGIN:VEVENT\r\nUID:weekly\r\nRECURRENCE-ID:20260112T090000Z\r\nDTSTAMP:20261201T000000Z\r\nDTSTART:20260112T110000Z\r\nDTEND:20260112T120000Z\r\nSUMMARY:Moved\r\nEND:VEVENT\r\n";
        server.Put(work, "weekly.ics", CalendarTesting.Weekly("weekly", "Weekly").Replace("END:VCALENDAR", exception + "END:VCALENDAR", StringComparison.Ordinal));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        Assert.Equal(2, fixture.Count("calendar_event"));
        Assert.Equal("I:2026-01-12T09:00:00.0000000+00:00", fixture.Scalar<string>("SELECT recurrence_id FROM calendar_event WHERE recurrence_id IS NOT NULL"));
        Assert.Null(fixture.Scalar<long?>("SELECT span_end FROM calendar_event WHERE recurrence_id IS NULL"));

        server.Put(work, "weekly.ics", CalendarTesting.Weekly("weekly", "Weekly (no exceptions)"));
        await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(1, fixture.Count("calendar_resource"));
        Assert.Equal("Weekly (no exceptions)", fixture.Scalar<string>("SELECT summary FROM calendar_event"));
        Assert.Equal(work.Resources["weekly.ics"].ETag, fixture.Scalar<string>("SELECT etag FROM calendar_resource"));
    }

    [Fact]
    public async Task A_pending_answer_is_projected_again_onto_a_newer_server_version()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "copy.ics", CalendarTesting.Event("sync-uid", "Sync"));
        await using var fixture = new CalendarFixture(server);
        await fixture.EnableAndSyncAsync();
        server.Intercept = request => request.Method == "PUT" ? Replies503() : null;
        await fixture.Writes.WriteBackAnswerAsync(
            new CalendarAnswerRequest(fixture.Account, CalendarTesting.Event("sync-uid", "Sync", "REQUEST"), InviteAnswer.Accepted, null), _cancellationToken);

        server.Put(work, "copy.ics", CalendarTesting.Event("sync-uid", "Sync", extra: "LOCATION:Room 9\r\n"));
        CalendarSyncStatus status = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarSyncState.Waiting, status.State);
        Assert.Equal("Room 9|accepted", fixture.Scalar<string>("SELECT location || '|' || my_participation FROM calendar_event"));
        Assert.Contains("CN=Me;PARTSTAT=NEEDS-ACTION", fixture.Scalar<string>("SELECT content FROM calendar_resource"), StringComparison.Ordinal);
        Assert.Contains("LOCATION:Room 9", fixture.Scalar<string>("SELECT content FROM calendar_resource"), StringComparison.Ordinal);
        Assert.Equal(work.Resources["copy.ics"].ETag, fixture.Scalar<string>("SELECT etag FROM calendar_resource"));
    }

    [Fact]
    public async Task Removing_the_account_deletes_its_calendar_data_and_stops_its_sync()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("work");
        server.Put(work, "copy.ics", CalendarTesting.Event("sync-uid", "Sync"));
        var mail = new MailStore(TimeProvider.System);
        await using var fixture = new CalendarFixture(server, mail: mail);
        await fixture.EnableAndSyncAsync();
        await WaitForAsync(fixture, statuses => statuses.Count == 1 && statuses[0].State == CalendarSyncState.Idle, () => fixture.Sync.StartAsync(_cancellationToken));

        // 迴圈的第一輪結束、等待下一輪時才直接寫入（測試的儲存只有一條連線）：一筆需要處理的意圖也要隨帳號刪除
        fixture.Storage.Connection.Execute(
            "INSERT INTO calendar_change (account_id, kind, payload, state, attention_reason, attention_at, created_at) VALUES (@Account, 'answer', '{}', 'attention', 'rejected', 0, 0)",
            new { Account = fixture.Account.Value });

        await WaitForAsync(
            fixture,
            statuses => statuses.Count == 0,
            () => fixture.Storage.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, transaction => mail.DeleteAccount(transaction, fixture.Account), _cancellationToken));

        foreach (string table in new[] { "calendar", "calendar_resource", "calendar_event", "calendar_change" })
        {
            Assert.Equal(0, fixture.Count(table));
        }
    }

    private static HttpResponseMessage Replies503() => new(System.Net.HttpStatusCode.ServiceUnavailable);

    private static string Uid(string text) => text.Split("\r\n").First(line => line.StartsWith("UID:", StringComparison.Ordinal))[4..];

    /// <summary>執行 <paramref name="action"/> 之後，等到之後的狀態通知符合條件（最多 30 秒）。</summary>
    private static async Task WaitForAsync(CalendarFixture fixture, Func<IReadOnlyList<CalendarSyncStatus>, bool> condition, Func<Task> action)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, EventArgs e)
        {
            if (condition(fixture.Sync.GetStatuses()))
            {
                reached.TrySetResult();
            }
        }

        fixture.Sync.StatusChanged += OnChanged;
        try
        {
            await action();
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }
        finally
        {
            fixture.Sync.StatusChanged -= OnChanged;
        }
    }
}
