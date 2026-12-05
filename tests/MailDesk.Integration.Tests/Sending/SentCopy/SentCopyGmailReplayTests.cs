using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sending;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.PostSend;
using MailDesk.Infrastructure.Sending.SentCopy;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Sync.Outbound;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.ProtocolTesting.Replay;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Sending.SentCopy;

/// <summary>
/// 使用標籤的帳號（Gmail）以重播腳本逐字核對命令：伺服器保存寄出的郵件，寄件副本是不需要，寄件副本的步驟不送出任何命令
/// （腳本中沒有的命令都會讓測試失敗，所以沒有 APPEND）；使用者要求核對結果待確認的寄送時，在所有郵件中以 Message-ID 找到它。
/// 帳號與識別碼都是虛構的；真實 Gmail 的行為另外以真實帳號驗證。
/// </summary>
public sealed class SentCopyGmailReplayTests : IAsyncDisposable
{
    private const string UserName = "alice@example.com";

    private const string Login =
        """
        S: * OK [CAPABILITY IMAP4rev1] Scripted server ready
        C: <tag> LOGIN alice@example.com <any>
        S: <tag> OK [CAPABILITY IMAP4rev1 X-GM-EXT-1 UIDPLUS MOVE LITERAL+] Logged in
        C: <tag> LIST "" ""
        S: * LIST (\Noselect) "/" ""
        S: <tag> OK LIST completed
        C: <tag> LIST "" "INBOX"
        S: * LIST () "/" INBOX
        S: <tag> OK LIST completed

        """;

    private const string Logout =
        """

        C: <tag> LOGOUT
        S: * BYE Logging out
        S: <tag> OK LOGOUT completed
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-sent-copy-replay", Guid.NewGuid().ToString("N"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync()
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

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_gmail_message_needs_no_sent_copy_and_the_sent_copy_step_sends_no_command()
    {
        await using ReplayEnvironment environment = ReplayEnvironment.Create(_root);
        SubmissionId submission = await environment.SubmitAsync("<gmail-sent@example.com>");
        await environment.Service.RecordResultAsync(submission, new SubmissionAccepted("250 2.0.0 OK"));

        await environment.RunAsync(Login + Logout);

        OutboxEntry entry = (await environment.Outbox.GetAsync(submission, Token))!;
        Assert.Equal(new SentCopyStatus(SentCopyPolicy.ServerSaves, SentCopyState.NotNeeded, null), entry.Copy);
        Assert.Equal(SubmissionState.Accepted, entry.State);
        Assert.Empty(entry.Actions);
    }

    [Fact]
    public async Task Reconciling_a_gmail_message_searches_all_mail_and_accepts_the_copy_it_finds()
    {
        await using ReplayEnvironment environment = ReplayEnvironment.Create(_root);
        SubmissionId submission = await environment.SubmitAsync("<gmail-unknown@example.com>");
        await environment.Service.RecordResultAsync(submission, new SubmissionOutcomeUnknown(new SubmissionError("Network", "ConnectionLost", null)));
        await environment.Commands.ReconcileAsync(submission, Token);

        // 子字串相同的候選（UID 40）以 ENVELOPE 排除，只有 Message-ID 完全相同的 UID 41 是寄出的郵件
        string exchange =
            """
            C: <tag> LIST "" "[Gmail]/All Mail"
            S: * LIST (\All \HasNoChildren) "/" "[Gmail]/All Mail"
            S: <tag> OK LIST completed
            C: <tag> LIST "" "[Gmail]"
            S: * LIST (\HasChildren \Noselect) "/" "[Gmail]"
            S: <tag> OK LIST completed
            C: <tag> SELECT "[Gmail]/All Mail"
            S: * FLAGS (\Answered \Flagged \Draft \Deleted \Seen)
            S: * OK [PERMANENTFLAGS (\Answered \Flagged \Draft \Deleted \Seen \*)] Flags permitted
            S: * 3 EXISTS
            S: * OK [UIDVALIDITY 11] UIDs valid
            S: * OK [UIDNEXT 42] Predicted next UID
            S: <tag> OK [READ-WRITE] SELECT completed
            C: <tag> UID SEARCH HEADER Message-ID <any>gmail-unknown@example.com<any>
            S: * SEARCH 40 41
            S: <tag> OK SEARCH completed
            C: <tag> UID FETCH 40:41 <any>
            S: * 2 FETCH (UID 40 X-GM-MSGID 1700000000000000330 ENVELOPE ("Tue, 01 Dec 2026 09:00:00 +0800" "Re" (("Bob" NIL "bob" "example.org")) (("Bob" NIL "bob" "example.org")) (("Bob" NIL "bob" "example.org")) (("Alice" NIL "alice" "example.com")) NIL NIL NIL "<re-gmail-unknown@example.com>"))
            S: * 3 FETCH (UID 41 X-GM-MSGID 1700000000000000333 ENVELOPE ("Tue, 01 Dec 2026 09:00:00 +0800" "Plan" (("Alice" NIL "alice" "example.com")) (("Alice" NIL "alice" "example.com")) (("Alice" NIL "alice" "example.com")) (("Bob" NIL "bob" "example.org")) NIL NIL NIL "<gmail-unknown@example.com>"))
            S: <tag> OK Success
            """;
        await environment.RunAsync(Login + exchange + Logout);

        OutboxEntry entry = (await environment.Outbox.GetAsync(submission, Token))!;
        Assert.Equal(SubmissionState.Accepted, entry.State);
        Assert.Equal(SentCopyState.Done, entry.Copy.State);
        (long folder, long epoch, long uid) = (await environment.QueryAsync<(long, long, long)>("SELECT copy_folder_id, copy_uid_validity, copy_uid FROM submission")).Single();
        Assert.Equal((environment.AllMail.Value, 11L, 41L), (folder, epoch, uid));
    }

    /// <summary>
    /// 一個 Gmail 帳號的郵件資料庫（使用標籤，所有郵件是被同步的資料夾）與寄送、寄件副本、送出後的處理；
    /// 寄件副本的工作在重播伺服器上的連線上執行一次。
    /// </summary>
    private sealed class ReplayEnvironment : IAsyncDisposable
    {
        private readonly StorageWriter _writer;
        private readonly StorageReader _reader;
        private readonly SubmissionChangeNotifier _notifier;
        private readonly SentCopyWorkSource _source;
        private readonly MailStore _store;
        private readonly SubmissionStore _submissions;

        private ReplayEnvironment(string root)
        {
            Directory.CreateDirectory(root);
            var connections = new StorageConnectionFactory(Path.Combine(root, "mail.db"));
            new MigrationRunner(connections, Path.Combine(root, "backups"), StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();
            _store = new MailStore(TimeProvider.System);
            _writer = new StorageWriter(connections, [_store], TimeProvider.System, NullLogger<StorageWriter>.Instance);
            _reader = new StorageReader(connections);
            var content = new ContentStore(Path.Combine(root, "content"), NullLogger<ContentStore>.Instance);
            _notifier = new SubmissionChangeNotifier(_writer, _writer);
            _submissions = new SubmissionStore(new DeletingDraftParticipant(), _notifier, TimeProvider.System, NullLogger<SubmissionStore>.Instance);
            Service = new SubmissionService(_writer, _reader, _submissions, TimeProvider.System);
            var copies = new SentCopyStore(_notifier, TimeProvider.System, NullLogger<SentCopyStore>.Instance);
            Commands = new SentCopyCommands(_writer, copies);
            var postSend = new PostSendProcessor(_reader, _writer, _submissions, new MailOperations(_writer, new OperationLog(TimeProvider.System), new MailActionPlanner()), NullLogger<PostSendProcessor>.Instance);
            _source = new SentCopyWorkSource(_reader, _writer, copies, Service, postSend, _notifier, content, TimeProvider.System, NullLoggerFactory.Instance);
            Outbox = new StorageSubmissionReader(_reader, _notifier, TimeProvider.System);
        }

        public SubmissionService Service { get; }

        public SentCopyCommands Commands { get; }

        public StorageSubmissionReader Outbox { get; }

        public AccountId Account { get; private set; }

        public FolderId AllMail { get; private set; }

        public static ReplayEnvironment Create(string root) => new(root);

        /// <summary>建立 Gmail 帳號與一份草稿，凍結成寄送並開始提交（之後由測試寫入提交的結果）。</summary>
        public async Task<SubmissionId> SubmitAsync(string messageId)
        {
            (AccountId account, FolderId allMail, long identity, long draft) = await _writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                t =>
                {
                    AccountId created = _store.AddAccount(t, new NewAccount(UserName, "Alice", AccountProvider.Gmail));
                    _store.SetUsesLabels(t, created, true);
                    FolderId folder = _store.UpsertCollection(t, created, CollectionKind.Folder, "[Gmail]/All Mail", "/", CollectionRole.All);
                    _store.UpsertCollection(t, created, CollectionKind.Label, "[Gmail]/Sent Mail", "/", CollectionRole.Sent);
                    long id = t.Connection.ExecuteScalar<long>("SELECT id FROM identity WHERE account_id = @account AND is_account = 1", new { account = created.Value }, t.Transaction);
                    long row = t.Connection.ExecuteScalar<long>(
                        "INSERT INTO draft (account_id, identity_id, kind, header_message_id, created_at, updated_at) VALUES (@account, @identity, 'new', @messageId, 0, 0) RETURNING id",
                        new { account = created.Value, identity = id, messageId },
                        t.Transaction);
                    return (created, folder, id, row);
                },
                Token);
            Account = account;
            AllMail = allMail;
            SubmissionId submission = await _writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                t => _submissions.Create(t, new NewSubmission
                {
                    Draft = new DraftId(draft),
                    Account = account,
                    Identity = new IdentityId(identity),
                    Content = ContentHash.Parse(new string('b', ContentHash.Length)),
                    Size = 100,
                    Envelope = new SubmissionEnvelope(UserName, ["bob@example.org"]),
                    MessageId = messageId,
                    Subject = "Plan",
                }),
                Token);
            Assert.IsType<SubmissionStarted>(await Service.BeginAsync(submission, Token));
            return submission;
        }

        /// <summary>以重播伺服器的腳本連線，執行一次寄件副本的工作，等腳本完全走完。</summary>
        public async Task RunAsync(string script)
        {
            await using ScriptedImapServer server = ScriptedImapServer.Start(ImapScript.Parse(script));
            ImapSession imap = await ProtocolTestSupport.Imap(new TestCredentialSource("fictional-password"), ProtocolTestSupport.RedirectTo(server.Host, server.Port))
                .ConnectAsync(ProtocolTestSupport.PasswordSettings("imap.gmail.com", 993, UserName), Token);
            await using (imap)
            {
                using IAccountOutboundWork work = _source.Create(Account, new NoHost());
                await work.RunAsync(new ReplaySession(imap, Account, [new SyncFolder(AllMail, "[Gmail]/All Mail", CollectionRole.All)]), Token);
            }

            await server.Completion;
        }

        public Task<List<T>> QueryAsync<T>(string sql) =>
            _reader.ReadAsync((connection, transaction) => connection.Query<T>(sql, transaction: transaction).AsList(), Token);

        public ValueTask DisposeAsync()
        {
            _source.Dispose();
            _notifier.Dispose();
            _writer.Dispose();
            _reader.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>以重播伺服器上的連線實作的寄出類工作工作階段；要求同步的資料夾只記錄下來。</summary>
    private sealed class ReplaySession(ImapSession imap, AccountId account, IReadOnlyList<SyncFolder> folders) : IOutboundSession
    {
        private uint _validity;

        public AccountId Account => account;

        public ServerCapabilities Capabilities => imap.Capabilities;

        public bool UsesLabels => true;

        public IReadOnlyList<SyncFolder> Folders => folders;

        public SyncFolder? FolderById(FolderId folder) => folders.FirstOrDefault(candidate => candidate.Id == folder);

        public SyncFolder? FolderByRole(CollectionRole role) => folders.FirstOrDefault(candidate => candidate.Role == role);

        public Task<T> CommandAsync<T>(Func<ImapSession, CancellationToken, Task<T>> command) => command(imap, Token);

        public Task CommandAsync(Func<ImapSession, CancellationToken, Task> command) => command(imap, Token);

        public async Task<uint> SelectAsync(string path)
        {
            if (!imap.OpenedForWriting || !string.Equals(imap.ExaminedFolder, path, StringComparison.Ordinal))
            {
                _validity = (await imap.SelectAsync(path, Token)).UidValidity;
            }

            return _validity;
        }

        public Task SyncFolderAsync(FolderId folder) => Task.CompletedTask;

        public Task ListFoldersAsync() => throw new InvalidOperationException("The folders are not listed again in this exchange.");
    }

    private sealed class NoHost : IOutboundWorkHost
    {
        public void Wake()
        {
        }
    }

    /// <summary>草稿只要求狀態轉換：凍結時改為已提交、接受時刪除。</summary>
    private sealed class DeletingDraftParticipant : IDraftSubmissionParticipant
    {
        public void MarkSubmitted(IWriteTransaction transaction, DraftId draft) =>
            transaction.Connection.Execute("UPDATE draft SET state = 'submitted' WHERE id = @id", new { id = draft.Value }, transaction.Transaction);

        public void ReturnToEditing(IWriteTransaction transaction, DraftId draft) =>
            transaction.Connection.Execute("UPDATE draft SET state = 'editing' WHERE id = @id", new { id = draft.Value }, transaction.Transaction);

        public void CompleteSent(IWriteTransaction transaction, DraftId draft) =>
            transaction.Connection.Execute("DELETE FROM draft WHERE id = @id", new { id = draft.Value }, transaction.Transaction);
    }
}
