using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Compose.Sync;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Sync.Outbound;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.ProtocolTesting.Replay;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Drafts;

/// <summary>
/// 使用標籤的帳號（Gmail）的草稿上傳，以重播腳本逐字核對命令：附加到草稿標籤的信箱、以 <c>UID FETCH</c> 取得新副本的 X-GM-MSGID、
/// 在草稿標籤的信箱以 <c>UID SEARCH X-GM-MSGID</c> 找到上一份副本後標記刪除並只清除它（<c>UID EXPUNGE</c>）。
/// 帳號與識別碼都是虛構的；真實 Gmail 的行為另外以真實帳號驗證。
/// </summary>
public sealed class DraftSyncGmailReplayTests : IAsyncDisposable
{
    private const string UserName = "alice@example.com";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-draft-replay", Guid.NewGuid().ToString("N"));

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
    public async Task A_gmail_draft_is_appended_to_the_drafts_label_and_its_previous_copy_is_deleted_by_its_gmail_message_id()
    {
        string script =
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

            # 附加到草稿標籤的信箱（已讀與草稿旗標），伺服器以 APPENDUID 回報新副本在那裡的 UID
            C: <tag> LIST "" "[Gmail]/Drafts"
            S: * LIST (\Drafts \HasNoChildren) "/" "[Gmail]/Drafts"
            S: <tag> OK LIST completed
            C: <tag> LIST "" "[Gmail]"
            S: * LIST (\HasChildren \Noselect) "/" "[Gmail]"
            S: <tag> OK LIST completed
            C: <tag> APPEND "[Gmail]/Drafts" (\Draft \Seen) {<any>+}
            C| <any>Bcc: carol@example.net<any>X-MailDesk-Draft-Revision: 2<any>
            # literal 之後的 CRLF 結束 APPEND 命令
            C:
            S: <tag> OK [APPENDUID 7 31] APPEND completed

            # 以 UID FETCH 取得新副本的 X-GM-MSGID（它在所有郵件中的識別鍵）
            C: <tag> SELECT "[Gmail]/Drafts"
            S: * FLAGS (\Answered \Flagged \Draft \Deleted \Seen)
            S: * OK [PERMANENTFLAGS (\Answered \Flagged \Draft \Deleted \Seen \*)] Flags permitted
            S: * 2 EXISTS
            S: * OK [UIDVALIDITY 7] UIDs valid
            S: * OK [UIDNEXT 32] Predicted next UID
            S: <tag> OK [READ-WRITE] SELECT completed
            C: <tag> UID FETCH 31 (UID X-GM-MSGID)
            S: * 2 FETCH (UID 31 X-GM-MSGID 1700000000000000222)
            S: <tag> OK Success

            # 上一份副本：在草稿標籤的信箱以 X-GM-MSGID 找到它的 UID，標記刪除後只清除它，不送一般 EXPUNGE
            C: <tag> UID SEARCH X-GM-MSGID 1700000000000000111
            S: * SEARCH 30
            S: <tag> OK SEARCH completed
            C: <tag> UID STORE 30 +FLAGS.SILENT (\Deleted)
            S: <tag> OK Success
            C: <tag> UID EXPUNGE 30
            S: * 1 EXPUNGE
            S: <tag> OK Success
            C: <tag> LOGOUT
            S: * BYE Logging out
            S: <tag> OK LOGOUT completed
            """;
        await using ScriptedImapServer server = ScriptedImapServer.Start(ImapScript.Parse(script));
        Directory.CreateDirectory(_root);
        var connections = new StorageConnectionFactory(Path.Combine(_root, "mail.db"));
        new MigrationRunner(connections, Path.Combine(_root, "backups"), StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();
        var store = new MailStore(TimeProvider.System);
        var content = new ContentStore(Path.Combine(_root, "content"), NullLogger<ContentStore>.Instance);
        using var writer = new StorageWriter(connections, [store], TimeProvider.System, NullLogger<StorageWriter>.Instance);
        using var reader = new StorageReader(connections);
        var drafts = new DraftStore(store, TimeProvider.System);
        (AccountId account, FolderId allMail, FolderId draftsLabel, DraftId draft) = await SeedAsync(writer, store, drafts);
        using var source = new DraftSyncWorkSource(
            reader,
            writer,
            drafts,
            new DraftChangeFeed(NullLogger<DraftChangeFeed>.Instance),
            new MessageAssembler(content),
            new StorageBodySource(reader, writer, store, content, new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance), NullLogger<StorageBodySource>.Instance),
            () => throw new InvalidOperationException("Nothing is downloaded when a draft is uploaded."),
            content,
            TimeProvider.System,
            NullLoggerFactory.Instance,
            System.Security.Cryptography.RandomNumberGenerator.Fill);

        ImapSession imap = await ProtocolTestSupport.Imap(new TestCredentialSource("fictional-password"), ProtocolTestSupport.RedirectTo(server.Host, server.Port))
            .ConnectAsync(ProtocolTestSupport.PasswordSettings("imap.gmail.com", 993, UserName), Token);
        var session = new ReplaySession(imap, account, [new SyncFolder(allMail, "[Gmail]/All Mail", CollectionRole.All)]);
        await using (imap)
        {
            using IAccountOutboundWork work = source.Create(account, new NoHost());
            await work.RunAsync(session, Token);
        }

        await server.Completion;
        List<(long Revision, long Synced, string State, long? Folder, long? Epoch, long? Uid, string? Gmail)> rows = await reader.ReadAsync(
            (connection, transaction) => connection.Query<(long, long, string, long?, long?, long?, string?)>(
                "SELECT revision, synced_revision, remote_state, remote_folder_id, remote_uid_validity, remote_uid, remote_gm_msgid FROM draft ORDER BY id",
                transaction: transaction).AsList(),
            Token);

        // 新副本記在草稿標籤的信箱（世代 7、UID 31）與它的 X-GM-MSGID；上一份副本的墓碑在刪除之後就完成了
        (long revision, long synced, string state, long? folder, long? epoch, long? uid, string? gmail) = Assert.Single(rows);
        Assert.Equal((2L, 2L, "synced"), (revision, synced, state));
        Assert.Equal((draftsLabel.Value, 7L, 31L, "1700000000000000222"), (folder, epoch, uid, gmail));
        Assert.Equal([allMail], session.Synced);
        Assert.NotEqual(default, draft);
    }

    /// <summary>
    /// 使用標籤的帳號：所有郵件（被同步的資料夾）與草稿標籤，以及一份已經同步過修訂 1、之後又修改的草稿
    /// （上一份副本在草稿標籤信箱的 UID 30、X-GM-MSGID 1700000000000000111）。
    /// </summary>
    private static async Task<(AccountId Account, FolderId AllMail, FolderId DraftsLabel, DraftId Draft)> SeedAsync(StorageWriter writer, MailStore store, DraftStore drafts) =>
        await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                AccountId account = store.AddAccount(t, new NewAccount(UserName, "Alice", AccountProvider.Gmail));
                store.SetUsesLabels(t, account, true);
                FolderId allMail = store.UpsertCollection(t, account, CollectionKind.Folder, "[Gmail]/All Mail", "/", CollectionRole.All);
                FolderId label = store.UpsertCollection(t, account, CollectionKind.Label, "[Gmail]/Drafts", "/", CollectionRole.Drafts);
                long identity = t.Connection.ExecuteScalar<long>("SELECT id FROM identity WHERE account_id = @account AND is_account = 1", new { account = account.Value }, t.Transaction);
                var addresses = new DraftAddresses([new EmailAddress("Bob", "bob@example.org")], [], [new EmailAddress(null, "carol@example.net")]);
                DraftId draft = drafts.Create(t, new NewDraft(account, DraftKind.New, "<gmail-draft@example.com>", DraftFormat.Html)
                {
                    Identity = new IdentityId(identity),
                    Addresses = addresses,
                    Subject = "Plan",
                    RemoteCopy = new DraftRemoteCopy(label, 7, 30, "1700000000000000111"),
                });
                drafts.Save(t, draft, 1, new DraftContent(new IdentityId(identity), addresses, "Plan v2", DraftFormat.Html, "{}", "<p>Second</p>", "Second"), userModified: true);
                return (account, allMail, label, draft);
            },
            Token);

    /// <summary>以重播伺服器上的連線實作的寄出類工作工作階段；要求同步的資料夾只記錄下來。</summary>
    private sealed class ReplaySession(ImapSession imap, AccountId account, IReadOnlyList<SyncFolder> folders) : IOutboundSession
    {
        private uint _validity;

        public List<FolderId> Synced { get; } = [];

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

        public Task SyncFolderAsync(FolderId folder)
        {
            Synced.Add(folder);
            return Task.CompletedTask;
        }

        public Task ListFoldersAsync() => throw new InvalidOperationException("The folders are not listed again in this exchange.");
    }

    private sealed class NoHost : IOutboundWorkHost
    {
        public void Wake()
        {
        }
    }
}
