using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.PostSend;
using MailDesk.Infrastructure.Sending.SentCopy;
using MailDesk.Infrastructure.Sending.Transport;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.OperationCrashHost;

/// <summary>
/// 寄件副本的情境：同步執行者帶著寄件副本工作（只在這些情境）。同步完成後凍結一封郵件、經產品的 SMTP 傳輸寄出並寫入已接受，
/// 寄件副本的附加途中由測試的代理決定終止的時機；重新啟動的情境另外啟動寄送工作者（啟動時的寄送復原），執行到寄件副本完成。
/// </summary>
internal static partial class Program
{
    /// <summary>寄件副本完成，而且它記下的副本在已確認狀態中（寄件備份同步過）。</summary>
    private const string SentCopyFinishedSql =
        """
        SELECT EXISTS (
            SELECT 1 FROM submission s
            JOIN placement p ON p.folder_id = s.copy_folder_id AND p.uid_validity = s.copy_uid_validity AND p.uid = s.copy_uid
            WHERE s.copy_state = 'done')
        """;

    private static bool IsSentCopyScenario(string scenario) => scenario is Protocol.SentCopyAppend or Protocol.SentCopyResume;

    /// <summary>寄送的狀態機、SMTP 傳輸與寄件副本的工作來源，全部以產品的元件組成。</summary>
    private static SentCopyParts CreateSentCopy(StorageReader reader, StorageWriter writer, OperationLog log, ContentStore content, IMailCredentialSource credentials)
    {
        var notifier = new SubmissionChangeNotifier(writer, writer);
        var submissions = new SubmissionStore(new HostDraftParticipant(), notifier, TimeProvider.System, NullLogger<SubmissionStore>.Instance);
        var service = new SubmissionService(writer, reader, submissions, TimeProvider.System);
        var copies = new SentCopyStore(notifier, TimeProvider.System, NullLogger<SentCopyStore>.Instance);
        var postSend = new PostSendProcessor(reader, writer, submissions, new MailOperations(writer, log, new MailActionPlanner()), NullLogger<PostSendProcessor>.Instance);
        var source = new SentCopyWorkSource(reader, writer, copies, service, postSend, notifier, content, TimeProvider.System, NullLoggerFactory.Instance);
        var transport = new SmtpSubmissionTransport(
            new SmtpConnector(credentials, new MailConnectionOptions(), NullLoggerFactory.Instance),
            content,
            TimeProvider.System,
            NullLogger<SmtpSubmissionTransport>.Instance);
        return new SentCopyParts(notifier, submissions, service, source, transport);
    }

    /// <summary>
    /// 凍結一封寄給 Bob 的郵件（快照寫入內容檔案區），以產品的 SMTP 傳輸寄出並寫入結果；接受之後跳過核對之前的等待，喚醒寄件副本工作。
    /// </summary>
    private static async Task SubmitAsync(StorageWriter writer, StorageReader reader, SentCopyParts parts, ContentStore content, AccountSettingsStore settings, AccountId account, AccountSyncActor actor)
    {
        long identity = await reader.ReadAsync(
            (connection, transaction) => connection.QuerySingle<long>("SELECT id FROM identity WHERE account_id = @Account AND is_account = 1", new { Account = account.Value }, transaction),
            CancellationToken.None);
        long draft = await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => transaction.Connection.ExecuteScalar<long>(
                "INSERT INTO draft (account_id, identity_id, kind, header_message_id, created_at, updated_at) VALUES (@Account, @Identity, 'new', @Header, 0, 0) RETURNING id",
                new { Account = account.Value, Identity = identity, Header = $"<{Protocol.SentMessage}>" },
                transaction.Transaction),
            CancellationToken.None);
        StoredAssembledMessage stored = await new MessageAssembler(content).AssembleToStoreAsync(
            new MessageAssembly
            {
                Purpose = MessageAssemblyPurpose.Submission,
                From = new MessageSender("Crash", "me@example.com"),
                Recipients = new DraftAddresses([new EmailAddress("Bob", "bob@example.org")], [], []),
                Subject = "Crash sent copy",
                MessageId = Protocol.SentMessage,
                Date = DateTimeOffset.Now,
                Format = DraftFormat.Plain,
                Text = "Sent before the crash",
            },
            CancellationToken.None);
        SubmissionId submission = await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => parts.Submissions.Create(transaction, new NewSubmission
            {
                Draft = new DraftId(draft),
                Account = account,
                Identity = new IdentityId(identity),
                Content = stored.Content,
                Size = stored.Size,
                Envelope = stored.Envelope!,
                MessageId = stored.MessageId,
                Subject = "Crash sent copy",
                Recipients = [new EmailAddress("Bob", "bob@example.org")],
            }),
            CancellationToken.None);

        if (await parts.Service.BeginAsync(submission, CancellationToken.None) is not SubmissionStarted started
            || (await settings.ReadAsync(account, CancellationToken.None)).Settings is not { } connection)
        {
            throw new InvalidOperationException("The submission did not start.");
        }

        SubmissionResult result = await parts.Transport.SubmitAsync(started.Ticket, connection, CancellationToken.None);
        await parts.Service.RecordResultAsync(submission, result);
        if (result is not SubmissionAccepted)
        {
            throw new InvalidOperationException($"The SMTP server did not accept the message: {result}");
        }

        // 子程序的測試不等 30 秒：直接讓寄件副本到期
        await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => transaction.Connection.Execute("UPDATE submission SET copy_next_attempt_at = 0 WHERE id = @Id", new { Id = submission.Value }, transaction.Transaction),
            CancellationToken.None);
        actor.WakeOutbound();
    }

    /// <summary>
    /// 重新啟動：先做啟動時的寄送復原、啟動寄送工作者（已接受的寄送不會再提交），等到寄件副本完成，再要求一輪完整的同步並等它完成。
    /// </summary>
    private static async Task FinishSentCopyAsync(StorageReader reader, AccountSettingsStore settings, SentCopyParts parts, AccountSyncActor actor, StatusWatch status)
    {
        await parts.Service.RecoverInterruptedAsync(CancellationToken.None);
        await using var worker = new SendingWorker(
            parts.Service,
            parts.Notifier,
            parts.Transport,
            settings,
            reader,
            new SystemNetworkAvailability(),
            null,
            null,
            TimeProvider.System,
            NullLogger<SendingWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        actor.WakeOutbound();
        await WaitUntilAsync(reader, SentCopyFinishedSql, null);
        DateTimeOffset requestedAt = DateTimeOffset.UtcNow;
        actor.SyncNow();
        await status.WaitForRoundAsync(requestedAt);
        await worker.StopAsync(CancellationToken.None);
    }

    /// <summary>寄件副本情境的元件。</summary>
    private sealed record SentCopyParts(
        SubmissionChangeNotifier Notifier,
        SubmissionStore Submissions,
        SubmissionService Service,
        SentCopyWorkSource Source,
        SmtpSubmissionTransport Transport) : IDisposable
    {
        public void Dispose()
        {
            Source.Dispose();
            Notifier.Dispose();
        }
    }

    /// <summary>草稿參與者的最小實作：凍結時改為已提交，提交成功時刪除草稿。</summary>
    private sealed class HostDraftParticipant : IDraftSubmissionParticipant
    {
        public void MarkSubmitted(IWriteTransaction transaction, DraftId draft) =>
            transaction.Connection.Execute("UPDATE draft SET state = 'submitted' WHERE id = @Id AND state = 'editing'", new { Id = draft.Value }, transaction.Transaction);

        public void ReturnToEditing(IWriteTransaction transaction, DraftId draft) =>
            transaction.Connection.Execute("UPDATE draft SET state = 'editing' WHERE id = @Id AND state = 'submitted'", new { Id = draft.Value }, transaction.Transaction);

        public void CompleteSent(IWriteTransaction transaction, DraftId draft) =>
            transaction.Connection.Execute("DELETE FROM draft WHERE id = @Id", new { Id = draft.Value }, transaction.Transaction);
    }
}
