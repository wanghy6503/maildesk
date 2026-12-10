using System.Text.Json;
using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Infrastructure.Calendar.Invitations;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Storage.Identities;
using MailDesk.Infrastructure.Tests.Compose;
using MailDesk.Infrastructure.Tests.Restore;
using MailDesk.Infrastructure.Tests.Sending.Freezing;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailDesk.Infrastructure.Tests.Calendar.Invitations;

/// <summary>
/// 寄送服務：待寄的記錄建立草稿、凍結並標示完成，每一封恰好交給寄送一次。各階段中斷之後以新的服務（重新啟動）繼續：
/// 建立草稿之後、凍結之前中斷時凍結一次；凍結之後、標示完成之前中斷時不再寄；完成的不再處理。只處理待寄與已建立草稿的記錄；
/// 沒有寄件身分時列入需要處理，再試一次之後寄出；還原後的暫停期間不寄。
/// </summary>
public sealed class CalendarInvitationSenderTests : IAsyncLifetime
{
    private const string Request =
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//MailDesk//MailDesk//EN\r\nMETHOD:REQUEST\r\nBEGIN:VEVENT\r\nUID:meeting@example.org\r\n"
        + "DTSTAMP:20261210T083015Z\r\nDTSTART:20261215T060000Z\r\nSUMMARY:Review\r\nORGANIZER;CN=Me:mailto:me@example.com\r\n"
        + "ATTENDEE;CN=Bob:mailto:bob@example.net\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    private readonly CancellationToken _token = TestContext.Current.CancellationToken;
    private FreezeFixture _freeze = null!;
    private ComposeAccount _account = null!;
    private byte _random = 10;

    private ComposeFixture Compose => _freeze.Compose;

    public async ValueTask InitializeAsync()
    {
        _freeze = new FreezeFixture();
        _account = await Compose.AccountAsync("me@example.com", "Me");
    }

    public async ValueTask DisposeAsync() => await _freeze.DisposeAsync();

    [Fact]
    public async Task A_pending_invitation_is_frozen_once_as_a_mail_with_the_calendar_part_and_marked_done()
    {
        long id = await InsertAsync();
        using CalendarInvitationSender sender = Sender();

        await sender.ProcessAsync(_token);
        await sender.ProcessAsync(_token);

        Assert.Equal(("done", 1L), (State(id), Submissions()));
        MimeMessage mail = SubmittedMail();
        Assert.Equal("Invitation: Review", mail.Subject);
        Assert.Equal(["bob@example.net"], mail.To.Mailboxes.Select(box => box.Address));
        Assert.Equal("me@example.com", mail.From.Mailboxes.Single().Address);
        TextPart calendar = mail.BodyParts.OfType<TextPart>().Single(part => part.ContentType.IsMimeType("text", "calendar"));
        Assert.Equal("REQUEST", calendar.ContentType.Parameters["method"]);
        Assert.Contains("UID:meeting@example.org", calendar.Text, StringComparison.Ordinal);
        Assert.Contains(mail.BodyParts.OfType<TextPart>(), part => part.IsPlain && part.Text.Contains("When:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_interruption_after_the_draft_and_before_freezing_freezes_it_once_after_restarting()
    {
        long id = await InsertAsync();
        using (CalendarInvitationSender crashed = Sender(new CrashingFreezer(_freeze.Freezer, beforeFreezing: true)))
        {
            await crashed.ProcessAsync(_token);
        }

        Assert.Equal(("drafted", 0L, 1L), (State(id), Submissions(), Drafts("editing")));

        using CalendarInvitationSender restarted = Sender();
        await restarted.ProcessAsync(_token);

        Assert.Equal(("done", 1L, 0L), (State(id), Submissions(), Drafts("editing")));
    }

    [Fact]
    public async Task An_interruption_after_freezing_and_before_marking_done_does_not_send_again_after_restarting()
    {
        long id = await InsertAsync();
        using (CalendarInvitationSender crashed = Sender(new CrashingFreezer(_freeze.Freezer, beforeFreezing: false)))
        {
            await crashed.ProcessAsync(_token);
        }

        Assert.Equal(("drafted", 1L), (State(id), Submissions()));

        using CalendarInvitationSender restarted = Sender();
        await restarted.ProcessAsync(_token);
        await restarted.ProcessAsync(_token);

        Assert.Equal(("done", 1L), (State(id), Submissions()));
    }

    [Fact]
    public async Task The_startup_draft_recovery_keeps_an_invitation_draft_so_it_is_still_sent_once()
    {
        long id = await InsertAsync();
        using (CalendarInvitationSender crashed = Sender(new CrashingFreezer(_freeze.Freezer, beforeFreezing: true)))
        {
            await crashed.ProcessAsync(_token);
        }

        // 啟動時刪除的是開啟過撰寫檢視而未修改的草稿；邀請郵件的草稿從不開啟，所以保留下來由寄送服務凍結
        await Compose.Service.RecoverAfterCrashAsync(_token);
        Assert.Equal(1L, Drafts("editing"));
        using CalendarInvitationSender restarted = Sender();
        await restarted.ProcessAsync(_token);

        Assert.Equal(("done", 1L), (State(id), Submissions()));
    }

    [Fact]
    public async Task A_drafted_invitation_whose_draft_is_gone_is_marked_done_without_sending()
    {
        long id = await InsertAsync(state: "drafted");
        using CalendarInvitationSender sender = Sender();

        await sender.ProcessAsync(_token);

        Assert.Equal(("done", 0L), (State(id), Submissions()));
    }

    [Theory]
    [InlineData("awaiting_write")]
    [InlineData("done")]
    [InlineData("attention")]
    public async Task Invitations_in_other_states_are_not_processed(string state)
    {
        long id = await InsertAsync(state: state);
        using CalendarInvitationSender sender = Sender();

        await sender.ProcessAsync(_token);

        Assert.Equal((state, 0L, 0L), (State(id), Submissions(), Drafts("editing")));
    }

    [Fact]
    public async Task Without_a_sending_identity_the_invitation_needs_attention_and_a_retry_sends_it()
    {
        long id = await InsertAsync();
        var identities = new SwitchableIdentities(new StorageIdentityDirectory(Compose.Storage)) { Empty = true };
        using CalendarInvitationSender sender = Sender(identities: identities);
        int changes = 0;
        sender.Changed += (_, _) => changes++;

        await sender.ProcessAsync(_token);

        CalendarInvitationProblem problem = Assert.Single(await sender.GetProblemsAsync(_token));
        Assert.Equal((id, CalendarInvitationKind.Request, CalendarInvitationProblemReason.IdentityUnavailable, "Invitation: Review"), (problem.Invitation.Value, problem.Kind, problem.Reason, problem.Subject));
        Assert.Equal((0L, 0L), (Submissions(), Drafts("editing")));

        identities.Empty = false;
        await sender.RetryAsync(problem.Invitation, _token);
        await sender.ProcessAsync(_token);

        Assert.Empty(await sender.GetProblemsAsync(_token));
        Assert.Equal(("done", 1L), (State(id), Submissions()));
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task Discarding_an_invitation_that_needs_attention_removes_it()
    {
        long id = await InsertAsync(state: "attention");
        using CalendarInvitationSender sender = Sender();

        await sender.DiscardAsync(new CalendarInvitationId(id), _token);
        await sender.DiscardAsync(new CalendarInvitationId(999), _token);

        Assert.Empty(await sender.GetProblemsAsync(_token));
        Assert.Equal(0L, Compose.Scalar<long>("SELECT count(*) FROM calendar_invitation"));
    }

    [Fact]
    public async Task Nothing_is_sent_while_the_restored_profile_is_held_and_the_release_sends_it()
    {
        long id = await InsertAsync();
        var hold = new TestRestoreHold(held: true);
        using CalendarInvitationSender sender = Sender(hold: hold);
        sender.Start();
        await sender.Idle;
        await sender.ProcessAsync(_token);

        Assert.Equal(("pending", 0L), (State(id), Submissions()));

        hold.Release(ComposeFixture.Start);
        await WaitUntilAsync(() => State(id) == "done", sender);
        Assert.Equal(1L, Submissions());
    }

    [Fact]
    public async Task Recording_a_proposal_queues_and_sends_it_from_my_attendee_identity()
    {
        IdentityId alias = await _freeze.AliasAsync(_account, "sales@example.com");
        using CalendarInvitationSender sender = Sender();
        sender.Start();
        string counter = Request.Replace("METHOD:REQUEST", "METHOD:COUNTER", StringComparison.Ordinal)
            .Replace("ORGANIZER;CN=Me:mailto:me@example.com", "ORGANIZER:mailto:boss@example.org", StringComparison.Ordinal)
            .Replace("ATTENDEE;CN=Bob:mailto:bob@example.net", "ATTENDEE;PARTSTAT=TENTATIVE:mailto:sales@example.com", StringComparison.Ordinal);

        CalendarInvitationId? id = await sender.RecordAsync(
            _account.Id,
            new CalendarInvitationPlan(CalendarInvitationMethod.Counter, ["boss@example.org"], counter, "New time proposed: Review", "When: later"),
            _token);
        Assert.Null(await sender.RecordAsync(_account.Id, new CalendarInvitationPlan(CalendarInvitationMethod.Counter, [], counter, "x", "y"), _token));

        await WaitUntilAsync(() => State(id!.Value.Value) == "done", sender);
        MimeMessage mail = SubmittedMail();
        Assert.Equal("sales@example.com", mail.From.Mailboxes.Single().Address);
        Assert.Equal("COUNTER", mail.BodyParts.OfType<TextPart>().Single(part => part.ContentType.IsMimeType("text", "calendar")).ContentType.Parameters["method"]);
        Assert.NotEqual(default, alias);
    }

    private CalendarInvitationSender Sender(ISendFreezer? freezer = null, IIdentityDirectory? identities = null, TestRestoreHold? hold = null) => new(
        Compose.Storage,
        Compose.Storage,
        identities ?? new StorageIdentityDirectory(Compose.Storage),
        Compose.Drafts,
        freezer ?? _freeze.Freezer,
        Compose.Content,
        Compose.Time,
        Fill,
        NullLogger<CalendarInvitationSender>.Instance,
        hold: hold);

    private Task<long> InsertAsync(string state = "pending") =>
        Compose.WriteAsync(t => t.Connection.ExecuteScalar<long>(
            """
            INSERT INTO calendar_invitation (account_id, change_id, method, recipients, calendar_text, subject, summary, state, created_at)
            VALUES (@account, 7, 'request', @recipients, @calendar, 'Invitation: Review', 'When: Tuesday', @state, 1) RETURNING id
            """,
            new { account = _account.Id.Value, recipients = JsonSerializer.Serialize(new[] { "bob@example.net" }), calendar = Request, state },
            t.Transaction));

    private string State(long id) => Compose.Scalar<string>("SELECT state FROM calendar_invitation WHERE id = @id", new { id });

    private long Submissions() => Compose.Scalar<long>("SELECT count(*) FROM submission");

    private long Drafts(string state) => Compose.Scalar<long>("SELECT count(*) FROM draft WHERE state = @state", new { state });

    private MimeMessage SubmittedMail() => _freeze.Snapshot(Compose.Scalar<string>("SELECT content_hash FROM submission"));

    private static async Task WaitUntilAsync(Func<bool> condition, CalendarInvitationSender sender)
    {
        for (int attempt = 0; attempt < 200 && !condition(); attempt++)
        {
            await sender.Idle;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }

    private void Fill(Span<byte> buffer)
    {
        for (int i = 0; i < buffer.Length; i++)
        {
            buffer[i] = _random++;
        }
    }

    /// <summary>凍結之前或之後中斷（以例外模擬當機）。</summary>
    private sealed class CrashingFreezer(ISendFreezer inner, bool beforeFreezing) : ISendFreezer
    {
        public Task<SendPreparation?> PrepareAsync(DraftId draft, string userText, int unfilledVariables, CancellationToken cancellationToken = default) =>
            inner.PrepareAsync(draft, userText, unfilledVariables, cancellationToken);

        public Task<bool> WaitForAttachmentsAsync(DraftId draft, CancellationToken cancellationToken = default) => inner.WaitForAttachmentsAsync(draft, cancellationToken);

        public async Task<SendFreezeResult> FreezeAsync(SendFreezeRequest request, CancellationToken cancellationToken = default)
        {
            if (beforeFreezing)
            {
                throw new InvalidOperationException("Interrupted before freezing.");
            }

            await inner.FreezeAsync(request, cancellationToken);
            throw new InvalidOperationException("Interrupted after freezing.");
        }
    }

    /// <summary>可以暫時沒有任何身分的寄件身分。</summary>
    private sealed class SwitchableIdentities(IIdentityDirectory inner) : IIdentityDirectory
    {
        public bool Empty { get; set; }

        public async Task<IReadOnlyList<SendingIdentity>> ListAsync(CancellationToken cancellationToken = default) =>
            Empty ? [] : await inner.ListAsync(cancellationToken);
    }
}
