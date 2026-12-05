using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.Transport;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.Integration.Tests.Sync;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Sending.Transport;

/// <summary>
/// SMTP 寄送的整合測試環境：暫存目錄中真正的郵件資料庫（所有移轉、單一寫入者、寄送狀態機）與內容檔案區，
/// 以產品的組裝寫入規範形式的快照，以產品的 SMTP 傳輸寄到行程內的 SMTP 伺服器（測試通常在前面架故障注入代理）。
/// </summary>
internal sealed class SmtpSendingHarness : IAsyncDisposable
{
    public const string Sender = "me@example.com";

    public static readonly string[] Recipients = ["bob@example.org", "carol@example.net", "dave@example.net"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-smtp-sending", Guid.NewGuid().ToString("N"));
    private SendingWorker? _worker;

    public SmtpSendingHarness(MailConnectionOptions? connection = null)
    {
        Directory.CreateDirectory(_root);
        var connections = new StorageConnectionFactory(Path.Combine(_root, "mail.db"));
        new MigrationRunner(connections, Path.Combine(_root, "backups"), StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();
        Mail = new MailStore(TimeProvider.System);
        Writer = new StorageWriter(connections, [Mail], TimeProvider.System, NullLogger<StorageWriter>.Instance);
        Reader = new StorageReader(connections);
        Content = new ContentStore(Path.Combine(_root, "content"), NullLogger<ContentStore>.Instance);
        Notifier = new SubmissionChangeNotifier(Writer, Writer);
        Store = new SubmissionStore(new DraftStateParticipant(), Notifier, TimeProvider.System, NullLogger<SubmissionStore>.Instance);
        Service = new SubmissionService(Writer, Reader, Store, TimeProvider.System);
        Credentials = new TestCredentialSource("fictional-password");
        Transport = new SmtpSubmissionTransport(
            new SmtpConnector(Credentials, connection ?? new MailConnectionOptions(), NullLoggerFactory.Instance),
            Content,
            TimeProvider.System,
            NullLogger<SmtpSubmissionTransport>.Instance);
    }

    public MailStore Mail { get; }

    public StorageWriter Writer { get; }

    public StorageReader Reader { get; }

    public ContentStore Content { get; }

    public SubmissionChangeNotifier Notifier { get; }

    public SubmissionStore Store { get; }

    public SubmissionService Service { get; }

    public TestCredentialSource Credentials { get; }

    public SmtpSubmissionTransport Transport { get; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>建立帳號、身分與草稿，組裝快照寫入內容檔案區，並建立一筆待送出的寄送。</summary>
    /// <param name="attachmentSize">附件的位元組數；0 表示沒有附件。內容傳送中斷線的情境需要夠大的內容。</param>
    /// <param name="existing">沿用的帳號；預設建立新的。</param>
    public async Task<Frozen> FreezeAsync(int attachmentSize = 0, AccountId? existing = null)
    {
        AccountId account = existing ?? await Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => Mail.AddAccount(t, new NewAccount(Sender, "Me", AccountProvider.Imap)),
            Token);
        IdentityId identity = new(await ScalarAsync<long>("SELECT id FROM identity WHERE account_id = @account AND is_account = 1", new { account = account.Value }));
        string messageId = $"{Guid.NewGuid():N}@example.com";
        DraftId draft = await Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => new DraftId(t.Connection.ExecuteScalar<long>(
                """
                INSERT INTO draft (account_id, identity_id, kind, header_message_id, created_at, updated_at)
                VALUES (@account, @identity, 'new', @messageId, 0, 0) RETURNING id
                """,
                new { account = account.Value, identity = identity.Value, messageId = $"<{messageId}>" },
                t.Transaction)),
            Token);

        byte[] attachment = new byte[attachmentSize];
        new Random(7).NextBytes(attachment);
        var assembler = new MessageAssembler(Content);
        StoredAssembledMessage stored = await assembler.AssembleToStoreAsync(
            new MessageAssembly
            {
                Purpose = MessageAssemblyPurpose.Submission,
                From = new MessageSender("Me", Sender),
                Recipients = new DraftAddresses(
                    [new EmailAddress("Bob", Recipients[0])],
                    [new EmailAddress(null, Recipients[1])],
                    [new EmailAddress(null, Recipients[2])]),
                Subject = "季度報告",
                MessageId = messageId,
                Date = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(8)),
                Format = DraftFormat.Html,
                Html = "<p>內容</p>",
                Text = "內容",
                Attachments = attachmentSize == 0
                    ? []
                    : [new AssemblyAttachment("report.bin", "application/octet-stream", AttachmentContent.FromBytes(attachment))],
            },
            Token);

        NewSubmission request = new()
        {
            Draft = draft,
            Account = account,
            Identity = identity,
            Content = stored.Content,
            Size = stored.Size,
            Envelope = stored.Envelope!,
            MessageId = stored.MessageId,
            Subject = "季度報告",
        };
        SubmissionId submission = await Writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t => Store.Create(t, request), Token);
        Assert.True(Content.TryOpenRead(stored.Content, out Stream? stream));
        using var bytes = new MemoryStream();
        await using (stream)
        {
            await stream.CopyToAsync(bytes, Token);
        }

        return new Frozen(submission, account, bytes.ToArray(), stored.Envelope!);
    }

    /// <summary>以寄送工作者的順序提交一次：開始（寫入提交中）、交給傳輸、寫入結果。</summary>
    public async Task<SubmissionResult> SubmitOnceAsync(Frozen frozen, AccountConnectionSettings settings)
    {
        SubmissionStarted started = Assert.IsType<SubmissionStarted>(await Service.BeginAsync(frozen.Submission, Token));
        SubmissionResult result = await Transport.SubmitAsync(started.Ticket, settings, Token);
        SubmissionCommandResult recorded = await Service.RecordResultAsync(frozen.Submission, result);
        Assert.Equal(SubmissionCommandStatus.Completed, recorded.Status);
        return result;
    }

    /// <summary>以這個環境的元件啟動寄送工作者；每個帳號都以 <paramref name="settings"/> 連線，網路一律可用，沒有帳號狀態。</summary>
    public async Task<SendingWorker> StartWorkerAsync(AccountConnectionSettings settings)
    {
        _worker = new SendingWorker(
            Service,
            Notifier,
            Transport,
            new FixedSettings(settings),
            Reader,
            new TestNetwork(),
            null,
            null,
            TimeProvider.System,
            NullLogger<SendingWorker>.Instance);
        await _worker.StartAsync(Token);
        return _worker;
    }

    public async Task<OutboxEntry> EntryAsync(SubmissionId submission) =>
        await new StorageSubmissionReader(Reader, Notifier, TimeProvider.System).GetAsync(submission, Token)
            ?? throw new InvalidOperationException("The submission does not exist.");

    public Task<T> ScalarAsync<T>(string sql, object? parameters = null) =>
        Reader.ReadAsync((connection, transaction) => connection.ExecuteScalar<T>(sql, parameters, transaction)!, Token);

    /// <summary>等到寄送的提交狀態成為 <paramref name="state"/>。</summary>
    public async Task WaitForStateAsync(SubmissionId submission, SubmissionState state)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        while ((await EntryAsync(submission)).State != state)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_worker is not null)
        {
            await _worker.DisposeAsync();
        }

        Notifier.Dispose();
        Writer.Dispose();
        Reader.Dispose();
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

    /// <summary>凍結的寄送與它的快照位元組、信封。</summary>
    public sealed record Frozen(SubmissionId Submission, AccountId Account, byte[] Snapshot, SubmissionEnvelope Envelope);

    /// <summary>只轉換草稿的狀態（已提交、回到編輯中、寄出後刪除）的草稿參與者；草稿的內容不在這些測試的範圍。</summary>
    private sealed class DraftStateParticipant : IDraftSubmissionParticipant
    {
        public void MarkSubmitted(IWriteTransaction transaction, DraftId draft) => Transition(transaction, draft, "editing", "submitted");

        public void ReturnToEditing(IWriteTransaction transaction, DraftId draft) => Transition(transaction, draft, "submitted", "editing");

        public void CompleteSent(IWriteTransaction transaction, DraftId draft) =>
            transaction.Connection.Execute("DELETE FROM draft WHERE id = @id", new { id = draft.Value }, transaction.Transaction);

        private static void Transition(IWriteTransaction transaction, DraftId draft, string from, string to)
        {
            int rows = transaction.Connection.Execute(
                "UPDATE draft SET state = @to WHERE id = @id AND state = @from",
                new { id = draft.Value, from, to },
                transaction.Transaction);
            if (rows != 1)
            {
                throw new InvalidOperationException($"The draft is not {from}.");
            }
        }
    }

    /// <summary>每個帳號都回傳同一份連線設定。</summary>
    private sealed class FixedSettings(AccountConnectionSettings settings) : IAccountSettingsStore
    {
        public Task<AccountSettingsReadResult> ReadAsync(AccountId account, CancellationToken cancellationToken = default) =>
            Task.FromResult(AccountSettingsReadResult.Loaded(settings));

        public Task<bool> WriteAsync(AccountId account, AccountConnectionSettings settings, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlySet<SecretId>> ListSecretsAsync(AccountId account, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
