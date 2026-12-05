using System.Globalization;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Sending;
using MailDesk.Integration.Tests.Mime;
using MailKit;

namespace MailDesk.Integration.Tests.Sending.SentCopy;

/// <summary>
/// 結果待確認的寄送由使用者要求核對：寄件備份中有完全相同的 Message-ID 時改為已接受、那一份就是寄件副本；沒有時維持結果待確認並說明，
/// 兩者都不再提交、不附加。送出後的處理：回覆讓來源郵件在伺服器上帶有 <c>\Answered</c>、轉寄帶有 <c>$Forwarded</c>，
/// 寄送並封存把來源的討論串移出收件匣。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class ReconcileAndPostSendDovecotTests(DovecotFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reconciling_an_unknown_outcome_finds_the_message_in_the_sent_folder_and_accepts_it_without_resending()
    {
        await using SentCopyHarness harness = await SentCopyHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        SentCopyHarness.Frozen frozen = await UnknownAsync(harness, "Did it go out?");

        // 伺服器其實收下並保存了它
        uint saved = await harness.AppendAsOtherClientAsync("Sent", frozen.MessageId, "Did it go out?", frozen.Snapshot);
        await harness.Commands.ReconcileAsync(frozen.Submission, Token);
        await harness.WaitUntilAsync(async () => (await harness.EntryAsync(frozen.Submission)).State == SubmissionState.Accepted, "the reconciled submission to be accepted", TimeSpan.FromSeconds(1));

        OutboxEntry entry = await harness.EntryAsync(frozen.Submission);
        Assert.Equal(SentCopyState.Done, entry.Copy.State);
        Assert.Null(entry.Reconciliation);
        Assert.Equal((long)saved, await harness.CopyUidAsync(frozen.Submission));
        Assert.Equal(0, harness.Appends());
        Assert.Empty(harness.Smtp.Messages);
        Assert.Single(await harness.ServerAsync());
    }

    [Fact]
    public async Task Reconciling_finds_nothing_keeps_the_outcome_unknown_and_records_that_the_sent_folder_has_no_copy()
    {
        await using SentCopyHarness harness = await SentCopyHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        SentCopyHarness.Frozen frozen = await UnknownAsync(harness, "Lost in transit");

        // 子字串相同的另一封郵件不算：Message-ID 必須完全相同
        await harness.AppendAsOtherClientAsync("Sent", "re-" + frozen.MessageId, "Other", null);
        await harness.Commands.ReconcileAsync(frozen.Submission, Token);
        await harness.WaitUntilAsync(async () => (await harness.EntryAsync(frozen.Submission)).Reconciliation?.State == ReconciliationState.NotFound, "the reconciliation to find nothing", TimeSpan.FromSeconds(1));

        OutboxEntry entry = await harness.EntryAsync(frozen.Submission);
        Assert.Equal(SubmissionState.OutcomeUnknown, entry.State);
        Assert.Equal(SentCopyState.NotStarted, entry.Copy.State);
        Assert.Contains(SubmissionAction.Resend, entry.Actions);
        Assert.Equal(0, harness.Appends());
        Assert.Empty(harness.Smtp.Messages);
        Assert.Contains(harness.Sync.Commands(), command => command.StartsWith("UID SEARCH", StringComparison.Ordinal) && command.Contains(frozen.MessageId, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_sent_reply_marks_its_source_answered_on_the_server()
    {
        await using SentCopyHarness harness = await SentCopyHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        (Core.Mailbox.MessageId source, string header, uint uid) = await harness.ReceiveAsync("Question");

        await harness.SendAsync("Re: Question", source, SubmissionReplyKind.Reply);

        await harness.WaitUntilAsync(async () => (await SourceAsync(harness, "INBOX", header))?.Flags.HasFlag(MessageFlags.Answered) == true, "the source to be answered on the server", TimeSpan.FromSeconds(1));
        Assert.Contains($"UID STORE {uid.ToString(CultureInfo.InvariantCulture)} +FLAGS.SILENT (\\Answered)", harness.Sync.Commands());
        Assert.Equal(["automatic"], await harness.Sync.QueryAsync<string>("SELECT DISTINCT source FROM operation_batch"));
        Assert.Equal(0L, (await harness.Sync.QueryAsync<long>("SELECT post_send_pending FROM submission")).Single());
    }

    [Fact]
    public async Task A_sent_forward_marks_its_source_with_the_forwarded_keyword_on_the_server()
    {
        await using SentCopyHarness harness = await SentCopyHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        (Core.Mailbox.MessageId source, string header, uint uid) = await harness.ReceiveAsync("Worth sharing");

        await harness.SendAsync("Fwd: Worth sharing", source, SubmissionReplyKind.Forward);

        await harness.WaitUntilAsync(async () => (await SourceAsync(harness, "INBOX", header))?.Keywords.Contains(ImapSession.ForwardedKeyword) == true, "the source to carry $Forwarded on the server", TimeSpan.FromSeconds(1));
        Assert.Contains($"UID STORE {uid.ToString(CultureInfo.InvariantCulture)} +FLAGS.SILENT ($Forwarded)", harness.Sync.Commands());

        // 同步讀回伺服器的旗標：已確認狀態也帶有已轉寄
        await harness.SyncNowAsync();
        Assert.Equal(16L, (await harness.Sync.QueryAsync<long>(
            "SELECT p.flags & 16 FROM placement p JOIN message m ON m.id = p.message_id WHERE m.header_message_id = @Header",
            new { Header = header })).Single());
    }

    [Fact]
    public async Task Send_and_archive_marks_the_source_and_moves_its_thread_out_of_the_inbox()
    {
        await using SentCopyHarness harness = await SentCopyHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        (Core.Mailbox.MessageId source, string header, _) = await harness.ReceiveAsync("Done with this");

        await harness.SendAsync("Re: Done with this", source, SubmissionReplyKind.Reply, SendAction.SendAndArchive);

        await harness.WaitUntilAsync(
            async () => await SourceAsync(harness, "INBOX", header) is null && (await SourceAsync(harness, "Archive", header))?.Flags.HasFlag(MessageFlags.Answered) == true,
            "the answered source to be archived on the server",
            TimeSpan.FromSeconds(1));
        harness.Sync.AssertBareExpunges();
    }

    /// <summary>凍結並開始提交，但結果不明（內容傳送後失去回覆）；SMTP 伺服器沒有收到任何郵件。</summary>
    private static async Task<SentCopyHarness.Frozen> UnknownAsync(SentCopyHarness harness, string subject)
    {
        SentCopyHarness.Frozen frozen = await harness.FreezeAsync(subject);
        Assert.IsType<SubmissionStarted>(await harness.Service.BeginAsync(frozen.Submission, Token));
        await harness.Service.RecordResultAsync(frozen.Submission, new SubmissionOutcomeUnknown(new SubmissionError("Network", "ConnectionLost", null)));
        return frozen;
    }

    private static async Task<ServerCopy?> SourceAsync(SentCopyHarness harness, string folder, string header) =>
        (await harness.ServerAsync(folder)).FirstOrDefault(copy => copy.MessageId == header);
}
