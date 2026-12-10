using System.Globalization;
using System.Security.Cryptography;
using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Content;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Calendar.Invitations;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.Freezing;
using MailDesk.Infrastructure.Sending.Transport;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Identities;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Integration.Tests.Dav;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.ProtocolTesting.Dav;
using MailDesk.ProtocolTesting.Smtp;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailDesk.Integration.Tests.Calendar;

/// <summary>
/// 伺服器不代寄邀請時由 MailDesk 寄出（Radicale 沒有排程寄件匣）：事件的編輯寫入 Radicale，寫入確認時記錄的邀請由寄送服務凍結，
/// 經產品的 SMTP 傳輸寄到行程內的 SMTP 伺服器。建立有來賓的事件寄出一封 <c>REQUEST</c>、移除一位來賓時他收到 <c>CANCEL</c>、
/// 刪除事件時來賓收到 <c>CANCEL</c>；能力描述是伺服器代寄時沒有任何郵件。
/// </summary>
[Collection(RadicaleCollectionDefinition.Name)]
public sealed class CalendarInvitationRadicaleTests(RadicaleFixture fixture) : IDisposable
{
    private const string Bob = "bob@example.net";
    private const string Carol = "carol@example.org";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-invitation-delivery", Guid.NewGuid().ToString("N"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 防毒或索引服務暫時開著檔案時留給系統清理暫存目錄
        }
    }

    [Fact]
    public async Task Creating_removing_a_guest_and_deleting_send_a_request_and_cancellations_over_smtp()
    {
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = false });
        await using CalendarInvitationEnvironment environment = await CalendarInvitationEnvironment.CreateAsync(fixture.Server, _root);
        await fixture.Server.CreateCalendarAsync(environment.Dav, "work", "Work", Token);
        await environment.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await environment.Editing.GetWritableCalendarsAsync(Token));

        CalendarEventEditResult created = await environment.Editing.CreateAsync(
            new CalendarCreateRequest(calendar.Id, Fields("Planning", [Guest(Bob), Guest(Carol)])),
            Token);
        Assert.Equal(CalendarEditOutcome.Queued, created.Outcome);
        await environment.SyncAndSendAsync(smtp);

        MimeMessage request = Assert.Single(smtp.Messages.Select(Parse));
        Assert.Equal("Invitation: Planning", request.Subject);
        Assert.Equal([Bob, Carol], request.To.Mailboxes.Select(box => box.Address));
        Assert.Equal(environment.Me, request.From.Mailboxes.Single().Address);
        TextPart part = Calendar(request);
        Assert.Equal("REQUEST", part.ContentType.Parameters["method"]);
        Assert.Contains("METHOD:REQUEST", part.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("BEGIN:VALARM", part.Text, StringComparison.Ordinal);

        EditableCalendarEvent target = (await environment.Editing.LoadAsync(created.Resource!.Value, null, Token))!;
        await environment.Editing.UpdateAsync(
            new CalendarUpdateRequest(target.Resource, null, CalendarEditScope.AllOccurrences, target.Fields, target.Fields with { Guests = [.. target.Fields.Guests.Where(guest => guest.Person.Address != Carol)] }),
            Token);
        await environment.SyncAndSendAsync(smtp);

        List<MimeMessage> afterRemoval = [.. smtp.Messages.Skip(1).Select(Parse)];
        Assert.Equal(2, afterRemoval.Count);
        MimeMessage update = Assert.Single(afterRemoval, mail => Calendar(mail).ContentType.Parameters["method"] == "REQUEST");
        Assert.Equal([Bob], update.To.Mailboxes.Select(box => box.Address));
        MimeMessage removed = Assert.Single(afterRemoval, mail => Calendar(mail).ContentType.Parameters["method"] == "CANCEL");
        Assert.Equal([Carol], removed.To.Mailboxes.Select(box => box.Address));
        Assert.Equal("Canceled: Planning", removed.Subject);

        EditableCalendarEvent remaining = (await environment.Editing.LoadAsync(created.Resource.Value, null, Token))!;
        await environment.Editing.DeleteAsync(new CalendarDeleteRequest(remaining.Resource, null, CalendarEditScope.AllOccurrences, remaining.Fields), Token);
        await environment.SyncAndSendAsync(smtp);

        MimeMessage cancel = Parse(Assert.Single(smtp.Messages.Skip(3)));
        Assert.Equal([Bob], cancel.To.Mailboxes.Select(box => box.Address));
        Assert.Equal("CANCEL", Calendar(cancel).ContentType.Parameters["method"]);
        Assert.Contains("STATUS:CANCELLED", Calendar(cancel).Text, StringComparison.Ordinal);
        Assert.Equal([4L], await environment.QueryAsync<long>("SELECT count(*) FROM calendar_invitation WHERE state = 'done'"));
    }

    [Fact]
    public async Task No_mail_is_sent_when_the_server_sends_the_invitations()
    {
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = false });
        await using CalendarInvitationEnvironment environment = await CalendarInvitationEnvironment.CreateAsync(fixture.Server, _root);
        await fixture.Server.CreateCalendarAsync(environment.Dav, "work", "Work", Token);
        await environment.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await environment.Editing.GetWritableCalendarsAsync(Token));
        await environment.ExecuteAsync(
            "UPDATE calendar SET capabilities = @capabilities",
            new { capabilities = (CalendarCapabilities.Unknown(canWrite: true) with { ServerSendsInvitations = true }).Serialize() });

        CalendarEventEditResult created = await environment.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, Fields("Planning", [Guest(Bob)])), Token);
        Assert.Equal(CalendarEditOutcome.Queued, created.Outcome);
        await environment.SendWithoutSyncAsync(smtp);

        Assert.Empty(smtp.Messages);
        Assert.Equal([0L], await environment.QueryAsync<long>("SELECT count(*) FROM calendar_invitation"));
        Assert.Equal([0L], await environment.QueryAsync<long>("SELECT count(*) FROM calendar_change"));
    }

    private static CalendarAttendee Guest(string address) => new(new InvitePerson(null, address), CalendarAttendeeRole.Required, InviteParticipation.NeedsAction);

    private static CalendarEventFields Fields(string summary, IReadOnlyList<CalendarAttendee> guests) => new()
    {
        Summary = summary,
        Location = "Room 9",
        Start = CalendarTime.At(new DateTimeOffset(2026, 12, 11, 14, 0, 0, TimeSpan.FromHours(8))),
        End = CalendarTime.At(new DateTimeOffset(2026, 12, 11, 15, 0, 0, TimeSpan.FromHours(8))),
        TimeZone = "Asia/Taipei",
        Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-10))],
        Guests = guests,
    };

    private static MimeMessage Parse(ReceivedSmtpMessage message) => MimeMessage.Load(new MemoryStream(message.Data.ToArray()), Token);

    private static TextPart Calendar(MimeMessage message) =>
        message.BodyParts.OfType<TextPart>().Single(part => part.ContentType.IsMimeType("text", "calendar"));
}
