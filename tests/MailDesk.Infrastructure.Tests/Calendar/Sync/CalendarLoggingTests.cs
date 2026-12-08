using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Tests.Dav;

namespace MailDesk.Infrastructure.Tests.Calendar.Sync;

/// <summary>同步與寫入的日誌只有識別碼、步驟、狀態碼與數量：沒有網址的路徑、標題、地點、與會者的位址與原文。</summary>
public sealed class CalendarLoggingTests
{
    [Fact]
    public async Task Sync_and_write_logs_leave_out_addresses_titles_locations_and_content()
    {
        var server = new FakeCalDav();
        FakeCalendar work = server.AddCalendar("private-calendar-name");
        server.Put(work, "secret-resource.ics", CalendarTesting.Event("secret-uid", "Confidential title", extra: "LOCATION:Hidden room\r\n"));
        var loggers = new RecordingLoggerFactory();
        await using var fixture = new CalendarFixture(server, loggers: loggers);
        await fixture.EnableAndSyncAsync();
        await fixture.Writes.WriteBackAnswerAsync(
            new CalendarAnswerRequest(fixture.Account, CalendarTesting.Event("secret-uid", "Confidential title", "REQUEST"), InviteAnswer.Accepted, null),
            TestContext.Current.CancellationToken);
        server.Intercept = request => request.Method == "PUT" ? Replies.Status(403) : null;
        await fixture.Sync.RunOnceAsync(fixture.Account, TestContext.Current.CancellationToken);

        Assert.NotEmpty(loggers.Entries);
        foreach (string forbidden in new[] { "private-calendar-name", "secret-resource", "secret-uid", "Confidential", "Hidden room", CalendarTesting.Me, CalendarTesting.Organizer, "/u/me/", "BEGIN:" })
        {
            Assert.DoesNotContain(loggers.Entries, entry => entry.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        }
    }
}
