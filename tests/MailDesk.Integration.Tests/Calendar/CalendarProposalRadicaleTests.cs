using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Integration.Tests.Dav;
using MailDesk.ProtocolTesting.Dav;
using MailDesk.ProtocolTesting.Smtp;
using Microsoft.Data.Sqlite;
using MimeKit;

namespace MailDesk.Integration.Tests.Calendar;

/// <summary>
/// 提議新時間對 Radicale 與行程內的 SMTP 伺服器：來賓從行事曆或邀請郵件提議時主辦人收到 <c>COUNTER</c>（只有我的與會者、暫定、新的時間與說明），
/// 我的副本不變；主辦人接受收到的提議時事件的時間改變並寄出更新，拒絕時提議的人收到 <c>DECLINECOUNTER</c>；
/// 收到取消時從行事曆移除我的副本（整個事件或只有那一次）。
/// </summary>
[Collection(RadicaleCollectionDefinition.Name)]
public sealed class CalendarProposalRadicaleTests(RadicaleFixture fixture) : IDisposable
{
    private const string Bob = "bob@example.net";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-proposal-delivery", Guid.NewGuid().ToString("N"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private RadicaleServer Server => fixture.Server;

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
    public async Task A_guest_proposal_from_the_calendar_sends_a_counter_to_the_organizer_and_keeps_my_copy()
    {
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = false });
        await using CalendarInvitationEnvironment environment = await CalendarInvitationEnvironment.CreateAsync(Server, _root);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", Token);
        await Server.PutAsync(environment.Dav, new Uri(work, "review.ics"), CalendarFiles.Event(environment.Me, "review@example.org", "Review"), "text/calendar", Token);
        await environment.EnableAndSyncAsync();
        CalendarResourceId resource = await environment.ResourceAsync("review.ics");

        CalendarProposalOutcome outcome = await environment.Actions.ProposeAsync(
            resource,
            null,
            new CalendarProposal(At("2026-12-10T11:00:00Z"), At("2026-12-10T12:00:00Z"), "Busy at nine"),
            Token);
        Assert.Equal(CalendarProposalOutcome.Queued, outcome);
        await environment.DeliverAsync(smtp);

        MimeMessage counter = Parse(Assert.Single(smtp.Messages));
        Assert.Equal([CalendarFiles.Organizer], counter.To.Mailboxes.Select(box => box.Address));
        Assert.Equal("New time proposed: Review", counter.Subject);
        string text = Calendar(counter, "COUNTER");
        Assert.Contains("METHOD:COUNTER", text, StringComparison.Ordinal);
        Assert.Equal(["DTSTART:20261210T110000Z"], CalendarFiles.Lines(text, "DTSTART"));
        Assert.Equal(["DTEND:20261210T120000Z"], CalendarFiles.Lines(text, "DTEND"));
        Assert.Equal(["COMMENT:Busy at nine"], CalendarFiles.Lines(text, "COMMENT"));
        string attendee = Assert.Single(CalendarFiles.Lines(text, "ATTENDEE"));
        Assert.Contains("PARTSTAT=TENTATIVE", attendee, StringComparison.Ordinal);
        Assert.EndsWith("mailto:" + environment.Me, attendee, StringComparison.Ordinal);
        Assert.Equal(["DTSTART:20261210T090000Z"], CalendarFiles.Lines(await environment.ServerContentAsync(new Uri(work, "review.ics")), "DTSTART"));
        Assert.Equal([0L], await environment.QueryAsync<long>("SELECT count(*) FROM calendar_change"));
    }

    [Fact]
    public async Task A_guest_proposal_from_the_invitation_mail_sends_a_counter_to_the_organizer()
    {
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = false });
        await using CalendarInvitationEnvironment environment = await CalendarInvitationEnvironment.CreateAsync(Server, _root);
        MessageId message = await environment.ReceiveAsync(CalendarFiles.Event(environment.Me, "mail@example.org", "Review", "REQUEST"), CalendarFiles.Organizer, "Invitation: Review");

        CalendarProposalOutcome outcome = await environment.Actions.ProposeAsync(
            message,
            new CalendarProposal(At("2026-12-10T13:00:00Z"), At("2026-12-10T14:00:00Z"), string.Empty),
            Token);
        Assert.Equal(CalendarProposalOutcome.Queued, outcome);
        await environment.DeliverAsync(smtp);

        MimeMessage counter = Parse(Assert.Single(smtp.Messages));
        Assert.Equal([CalendarFiles.Organizer], counter.To.Mailboxes.Select(box => box.Address));
        string text = Calendar(counter, "COUNTER");
        Assert.Equal(["DTSTART:20261210T130000Z"], CalendarFiles.Lines(text, "DTSTART"));
        Assert.Empty(CalendarFiles.Lines(text, "COMMENT"));
    }

    [Fact]
    public async Task The_organizer_accepts_a_proposal_by_moving_the_event_and_declines_with_a_declinecounter()
    {
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start(new SmtpServerOptions { EightBitMime = false });
        await using CalendarInvitationEnvironment environment = await CalendarInvitationEnvironment.CreateAsync(Server, _root);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", Token);
        await environment.EnableAndSyncAsync();
        CalendarInfo calendar = Assert.Single(await environment.Editing.GetWritableCalendarsAsync(Token));
        CalendarEventEditResult created = await environment.Editing.CreateAsync(new CalendarCreateRequest(calendar.Id, Planning()), Token);
        await environment.SyncAndSendAsync(smtp);
        Assert.Single(smtp.Messages);
        string uid = Assert.Single(await environment.QueryAsync<string>("SELECT uid FROM calendar_resource"));
        MessageId proposal = await environment.ReceiveAsync(Counter(uid, environment.Me), Bob, "New time proposed: Planning");

        MessageInvite? invite = await environment.Invites.GetAsync(proposal, Token);
        Assert.Equal((InviteMethod.Counter, true, "Later please"), (invite?.Invite.Method, invite?.OrganizerIsMe, invite?.Invite.Comment));
        Assert.Equal(created.Resource, invite!.Calendar?.Copy?.Resource);

        CalendarEventEditResult? accepted = await environment.Actions.AcceptProposalAsync(proposal, Token);
        Assert.Equal(CalendarEditOutcome.Queued, accepted?.Outcome);
        await environment.SyncAndSendAsync(smtp);

        Uri resource = new(work, Assert.Single(await environment.QueryAsync<string>("SELECT href FROM calendar_resource")));
        Assert.Equal(["DTSTART;TZID=Asia/Taipei:20261211T160000"], CalendarFiles.Lines(await environment.ServerContentAsync(resource), "DTSTART;TZID"));
        MimeMessage update = Parse(smtp.Messages[1]);
        Assert.Equal([Bob], update.To.Mailboxes.Select(box => box.Address));
        Assert.Contains("DTSTART;TZID=Asia/Taipei:20261211T160000", Calendar(update, "REQUEST"), StringComparison.Ordinal);

        Assert.Equal(CalendarProposalOutcome.Queued, await environment.Actions.DeclineProposalAsync(proposal, Token));
        await environment.DeliverAsync(smtp);

        MimeMessage declined = Parse(smtp.Messages[2]);
        Assert.Equal([Bob], declined.To.Mailboxes.Select(box => box.Address));
        Assert.Equal("Proposed time declined: Planning", declined.Subject);
        string text = Calendar(declined, "DECLINECOUNTER");
        Assert.Contains("METHOD:DECLINECOUNTER", text, StringComparison.Ordinal);
        Assert.Empty(CalendarFiles.Lines(text, "COMMENT"));
    }

    [Fact]
    public async Task A_cancellation_removes_my_whole_copy_or_only_the_cancelled_occurrence()
    {
        await using CalendarInvitationEnvironment environment = await CalendarInvitationEnvironment.CreateAsync(Server, _root);
        Uri work = await Server.CreateCalendarAsync(environment.Dav, "work", "Work", Token);
        await Server.PutAsync(environment.Dav, new Uri(work, "review.ics"), CalendarFiles.Event(environment.Me, "review@example.org", "Review"), "text/calendar", Token);
        await Server.PutAsync(environment.Dav, new Uri(work, "weekly.ics"), CalendarFiles.Weekly(environment.Me, "weekly@example.org"), "text/calendar", Token);
        await environment.EnableAndSyncAsync();
        MessageId whole = await environment.ReceiveAsync(CalendarFiles.Event(environment.Me, "review@example.org", "Review", "CANCEL"), CalendarFiles.Organizer, "Canceled: Review");
        MessageId once = await environment.ReceiveAsync(
            CalendarFiles.Occurrence(environment.Me, "weekly@example.org").Replace("METHOD:REQUEST", "METHOD:CANCEL", StringComparison.Ordinal),
            CalendarFiles.Organizer,
            "Canceled: Weekly");
        MessageId request = await environment.ReceiveAsync(CalendarFiles.Event(environment.Me, "review@example.org", "Review", "REQUEST"), CalendarFiles.Organizer, "Invitation: Review");

        Assert.Equal(CalendarEditOutcome.Queued, (await environment.Actions.RemoveCancelledAsync(whole, Token))?.Outcome);
        Assert.Equal(CalendarEditOutcome.Queued, (await environment.Actions.RemoveCancelledAsync(once, Token))?.Outcome);
        Assert.Null(await environment.Actions.RemoveCancelledAsync(request, Token));

        Assert.Equal(
            [(await environment.ResourceAsync("review.ics"), (CalendarTime?)null), (await environment.ResourceAsync("weekly.ics"), At("2026-12-14T09:00:00Z"))],
            environment.Cancellations.Calls);
    }

    private static CalendarTime At(string value) => CalendarTime.At(DateTimeOffset.Parse(value, CultureInfo.InvariantCulture));

    private static CalendarEventFields Planning() => new()
    {
        Summary = "Planning",
        Start = CalendarTime.At(new DateTimeOffset(2026, 12, 11, 14, 0, 0, TimeSpan.FromHours(8))),
        End = CalendarTime.At(new DateTimeOffset(2026, 12, 11, 15, 0, 0, TimeSpan.FromHours(8))),
        TimeZone = "Asia/Taipei",
        Guests = [new CalendarAttendee(new InvitePerson("Bob", Bob), CalendarAttendeeRole.Required, InviteParticipation.NeedsAction)],
    };

    /// <summary>Bob 提議把事件改到 2026-12-11 08:00 UTC（台北 16:00）。</summary>
    private static string Counter(string uid, string me) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Example//Calendar//EN\r\nMETHOD:COUNTER\r\nBEGIN:VEVENT\r\nUID:" + uid
        + "\r\nDTSTAMP:20261205T000000Z\r\nSEQUENCE:0\r\nDTSTART:20261211T080000Z\r\nDTEND:20261211T090000Z\r\nSUMMARY:Planning"
        + "\r\nORGANIZER:mailto:" + me + "\r\nATTENDEE;CN=Bob;PARTSTAT=TENTATIVE:mailto:" + Bob + "\r\nCOMMENT:Later please\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    private static MimeMessage Parse(ReceivedSmtpMessage message) => MimeMessage.Load(new MemoryStream(message.Data.ToArray()), Token);

    private static string Calendar(MimeMessage message, string method)
    {
        TextPart part = message.BodyParts.OfType<TextPart>().Single(item => item.ContentType.IsMimeType("text", "calendar"));
        Assert.Equal(method, part.ContentType.Parameters["method"]);
        return part.Text;
    }
}
