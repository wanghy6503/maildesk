using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.RemoteSearch;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.ProtocolTesting.Replay;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.RemoteSearch;

/// <summary>
/// 以重播腳本逐字核對遠端搜尋的命令與回應處理：Gmail 的 <c>X-GM-RAW</c>（範圍的標籤、原文 OR 正規化值、UTF-8 字元集）、
/// 本機已有副本的命中不再抓取、本機沒有的以完整摘要寫入並帶上 X-GM-LABELS 的標籤、不改變同步檢查點；
/// 以及伺服器不支援 UTF-8 字元集時的錯誤。帳號與識別碼都是虛構的；真實 Gmail 的行為另外以真實帳號驗證。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class RemoteSearchReplayTests : IAsyncDisposable
{
    private const string UserName = "alice@example.com";

    private const string SignIn =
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

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-remote-search-replay", Guid.NewGuid().ToString("N"));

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
    public async Task Gmail_searches_all_mail_with_x_gm_raw_and_writes_the_hits_that_are_not_local_with_their_labels()
    {
        string script =
            SignIn +
            """
            C: <tag> LIST "" "[Gmail]/All Mail"
            S: * LIST (\All \HasNoChildren) "/" "[Gmail]/All Mail"
            S: <tag> OK LIST completed
            C: <tag> LIST "" "[Gmail]"
            S: * LIST (\HasChildren \Noselect) "/" "[Gmail]"
            S: <tag> OK LIST completed
            C: <tag> EXAMINE "[Gmail]/All Mail"
            S: * FLAGS (\Answered \Flagged \Draft \Deleted \Seen)
            S: * OK [PERMANENTFLAGS ()] Flags permitted.
            S: * OK [UIDVALIDITY 11] UIDs valid.
            S: * 12 EXISTS
            S: * OK [UIDNEXT 20] Predicted next UID.
            S: <tag> OK [READ-ONLY] [Gmail]/All Mail selected. (Success)

            # 範圍是收件匣；主旨以原文 OR 正規化值；有非 ASCII 的值所以加上 CHARSET UTF-8
            C: <tag> UID SEARCH CHARSET UTF-8 X-GM-RAW {<any>+}
            C| in:inbox (subject:报告 OR subject:報告) has:attachment
            # literal 之後的 CRLF 結束 SEARCH 命令
            C:
            S: * SEARCH 5 9
            S: <tag> OK SEARCH completed (Success)

            # UID 9 本機已有副本：只抓取 UID 5 的完整摘要
            C: <tag> UID FETCH 5 (UID FLAGS INTERNALDATE RFC822.SIZE ENVELOPE BODYSTRUCTURE X-GM-MSGID X-GM-THRID X-GM-LABELS BODY.PEEK[HEADER.FIELDS (LIST-UNSUBSCRIBE LIST-UNSUBSCRIBE-POST REFERENCES)])
            S: * 3 FETCH (X-GM-THRID 1802345678901234567 X-GM-MSGID 1802345678900000005 X-GM-LABELS (\Inbox Projects) UID 5 INTERNALDATE "01-Mar-2025 09:00:00 +0000" FLAGS (\Seen) RFC822.SIZE 4096 ENVELOPE ("Sat, 01 Mar 2025 09:00:00 +0000" "Q1 report" (("Carol" NIL "carol" "example.net")) (("Carol" NIL "carol" "example.net")) (("Carol" NIL "carol" "example.net")) ((NIL NIL "alice" "example.com")) NIL NIL NIL "<report-5@example.net>") BODYSTRUCTURE (("TEXT" "PLAIN" ("CHARSET" "UTF-8") NIL NIL "8BIT" 120 4 NIL NIL NIL NIL)("APPLICATION" "PDF" ("NAME" "报告.pdf") NIL NIL "BASE64" 2000 NIL ("ATTACHMENT" ("FILENAME" "report.pdf")) NIL NIL) "MIXED" ("BOUNDARY" "b1") NIL NIL NIL) BODY[HEADER.FIELDS (LIST-UNSUBSCRIBE LIST-UNSUBSCRIBE-POST REFERENCES)] {2}
            S|
            S|
            S: )
            S: <tag> OK Success
            """ +
            Logout;
        await using ScriptedImapServer server = ScriptedImapServer.Start(ImapScript.Parse(script));
        await using Storage storage = await Storage.CreateAsync(_root);
        GmailSeed seed = await storage.SeedGmailAsync();
        var planner = new RemoteSearchPlanner(seed.Catalog, new FixedNormalizer(), new DateOnly(2026, 12, 6), TimeZoneInfo.Utc);
        SearchNode query = SearchQueryParser.Parse("subject:报告 has:attachment", seed.Catalog).Query!;
        RemoteSearchPlan plan = planner.Plan(query, seed.Account, [seed.AllMailFolder], [seed.InboxLabel], includeTrashAndSpam: false);
        RemoteFolderQuery folderQuery = Assert.Single(plan.Folders);
        Assert.Equal("in:inbox (subject:报告 OR subject:報告) has:attachment", folderQuery.GmailRaw);

        var commands = new RemoteSearchCommands(storage.Reader, storage.Writer, storage.Store, seed.Account.Id);
        LabelDirectory labels = seed.Labels.Clone();
        RemoteFolderHits hits;
        RemoteBringInOutcome outcome;
        ImapSession imap = await ProtocolTestSupport.Imap(new TestCredentialSource("fictional-password"), ProtocolTestSupport.RedirectTo(server.Host, server.Port))
            .ConnectAsync(ProtocolTestSupport.PasswordSettings("imap.gmail.com", 993, UserName), Token);
        await using (imap)
        {
            uint validity = (await imap.ExamineAsync("[Gmail]/All Mail", Token)).UidValidity;
            hits = await commands.SearchAsync(imap, seed.AllMail, validity, folderQuery.Query, Token);
            outcome = await commands.BringInAsync(imap, seed.AllMail, validity, hits.UidValidity, hits.Uids, labels, Token);
        }

        await server.Completion;
        Assert.Equal(11u, hits.UidValidity);
        Assert.Equal([9u, 5u], hits.Uids);
        MessageId written = Assert.Single(outcome.Result.Written);
        Assert.Equal([seed.LocalMessage, written], outcome.Result.Messages);
        Assert.False(outcome.LabelsCreated);

        // 新郵件：副本在所有郵件（檢查點的世代、UID 5），標籤取自 X-GM-LABELS；檢查點不變
        Assert.Equal([(seed.AllMail.Value, 11L, 5L)], await storage.QueryAsync<(long, long, long)>("SELECT folder_id, uid_validity, uid FROM placement WHERE message_id = @Id", new { Id = written.Value }));
        Assert.Equal(
            [seed.InboxLabel.Value, seed.ProjectsLabel.Value],
            await storage.QueryAsync<long>("SELECT label_id FROM message_label WHERE message_id = @Id ORDER BY label_id", new { Id = written.Value }));
        Assert.Equal(["Q1 report"], await storage.QueryAsync<string>("SELECT subject FROM message WHERE id = @Id", new { Id = written.Value }));
        Assert.Equal([(15L, 15L)], await storage.QueryAsync<(long, long)>("SELECT uid_next, synced_min_uid FROM folder_sync WHERE folder_id = @Id", new { Id = seed.AllMail.Value }));
    }

    [Fact]
    public async Task A_server_without_the_utf8_charset_rejects_the_search_with_badcharset_and_the_connection_stays_usable()
    {
        string script =
            SignIn +
            """
            C: <tag> EXAMINE INBOX
            S: * FLAGS (\Answered \Flagged \Draft \Deleted \Seen)
            S: * OK [UIDVALIDITY 3] UIDs valid.
            S: * 4 EXISTS
            S: * OK [UIDNEXT 5] Predicted next UID.
            S: <tag> OK [READ-ONLY] EXAMINE completed
            C: <tag> UID SEARCH CHARSET UTF-8 TEXT {<any>+}
            C| 報價單
            C:
            S: <tag> NO [BADCHARSET (US-ASCII)] The charset is not supported

            # MailKit 自動以 US-ASCII 再送一次，非 ASCII 的字元成為問號：這次的結果不採用
            C: <tag> UID SEARCH TEXT {3+}
            C| <any>
            C:
            S: * SEARCH 1 2 3 4
            S: <tag> OK SEARCH completed

            # 連線仍然可以使用
            C: <tag> UID SEARCH TEXT quote
            S: * SEARCH 2
            S: <tag> OK SEARCH completed
            """ +
            Logout;
        await using ScriptedImapServer server = ScriptedImapServer.Start(ImapScript.Parse(script));
        ImapSession imap = await ProtocolTestSupport.Imap(new TestCredentialSource("fictional-password"), ProtocolTestSupport.RedirectTo(server.Host, server.Port))
            .ConnectAsync(ProtocolTestSupport.PasswordSettings("imap.example.com", 993, UserName), Token);
        MailErrorException failure;
        await using (imap)
        {
            await imap.ExamineAsync("INBOX", Token);
            failure = await Assert.ThrowsAsync<MailErrorException>(() => imap.SearchAsync(global::MailKit.Search.SearchQuery.MessageContains("報價單"), Token));
            Assert.True(imap.IsConnected);

            Assert.Equal([2u], await imap.SearchAsync(global::MailKit.Search.SearchQuery.MessageContains("quote"), Token));
        }

        await server.Completion;
        Assert.True(ImapErrorClassifier.HasResponseCode(failure.Error, "BADCHARSET"), failure.Error.ToString());
        Assert.Equal(MailErrorReason.CommandRejected, failure.Error.Reason);
    }

    /// <summary>測試用的簡繁通用：只把「报告」換成「報告」。</summary>
    private sealed class FixedNormalizer : ISearchTextNormalizer
    {
        public string? VariantsVersion => "replay-1";

        public event EventHandler? VersionChanged
        {
            add { }
            remove { }
        }

        public string? Normalize(string text) => text.Contains("报告", StringComparison.Ordinal) ? text.Replace("报告", "報告", StringComparison.Ordinal) : null;
    }

    /// <summary>使用標籤的帳號：所有郵件資料夾（世代 11、已同步範圍是空的 15 到 15）、收件匣與 Projects 標籤，以及一封在 UID 9 的郵件。</summary>
    private sealed record GmailSeed(
        RemoteSearchAccount Account,
        FolderId AllMail,
        FolderId InboxLabel,
        FolderId ProjectsLabel,
        MessageId LocalMessage,
        SearchLocationCatalog Catalog,
        LabelDirectory Labels)
    {
        public RemoteSearchFolder AllMailFolder => new(AllMail, "[Gmail]/All Mail", CollectionRole.All);
    }

    /// <summary>暫存目錄中的郵件資料庫（郵件儲存與全文索引）。</summary>
    private sealed class Storage : IAsyncDisposable
    {
        private Storage(StorageWriter writer, StorageReader reader, MailStore store)
        {
            Writer = writer;
            Reader = reader;
            Store = store;
        }

        public StorageWriter Writer { get; }

        public StorageReader Reader { get; }

        public MailStore Store { get; }

        public static Task<Storage> CreateAsync(string root)
        {
            Directory.CreateDirectory(root);
            var connections = new StorageConnectionFactory(Path.Combine(root, "mail.db"));
            new MigrationRunner(connections, Path.Combine(root, "backups"), StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();
            var store = new MailStore(TimeProvider.System);
            var content = new ContentStore(Path.Combine(root, "content"), NullLogger<ContentStore>.Instance);
            var writer = new StorageWriter(connections, [store, new SearchIndex(content)], TimeProvider.System, NullLogger<StorageWriter>.Instance);
            return Task.FromResult(new Storage(writer, new StorageReader(connections), store));
        }

        public Task<GmailSeed> SeedGmailAsync() =>
            Writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                t =>
                {
                    AccountId account = Store.AddAccount(t, new NewAccount(UserName, "Alice", AccountProvider.Gmail));
                    Store.SetUsesLabels(t, account, true);
                    FolderId allMail = Store.UpsertCollection(t, account, CollectionKind.Folder, "[Gmail]/All Mail", "/", CollectionRole.All);
                    FolderId inbox = Store.UpsertCollection(t, account, CollectionKind.Label, "INBOX", "/", CollectionRole.Inbox);
                    FolderId projects = Store.UpsertCollection(t, account, CollectionKind.Label, "Projects", "/", CollectionRole.General);
                    SyncCheckpointStore.Write(t, allMail, new SyncCheckpoint(11, 15, 15, null, null));
                    StoredMessage local = Store.WriteMessage(t, account, new IncomingMessage
                    {
                        MessageIdHeader = "<report-9@example.net>",
                        ProviderMessageId = "1802345678900000009",
                        ProviderThreadId = "1802345678901234567",
                        Subject = "Q2 报告",
                        ReceivedAt = new DateTimeOffset(2025, 6, 1, 9, 0, 0, TimeSpan.Zero),
                    });
                    Store.UpsertPlacement(t, local.Id, allMail, 11, 9, PlacementFlagSet.Seen);
                    var catalog = new SearchLocationCatalog(
                    [
                        new SearchLocation(allMail, account, SearchLocationKind.Folder, SearchLocationRole.Archive, "[Gmail]/All Mail", "All Mail"),
                        new SearchLocation(inbox, account, SearchLocationKind.Label, SearchLocationRole.Inbox, "INBOX", "Inbox"),
                        new SearchLocation(projects, account, SearchLocationKind.Label, null, "Projects", "Projects"),
                    ]);
                    var labels = new LabelDirectory(
                        new Dictionary<string, FolderId> { ["INBOX"] = inbox, ["Projects"] = projects },
                        new Dictionary<GmailSystemLabel, FolderId> { [GmailSystemLabel.Inbox] = inbox },
                        "/");
                    return new GmailSeed(new RemoteSearchAccount(account, UserName, "Alice", UsesLabels: true), allMail, inbox, projects, local.Id, catalog, labels);
                },
                Token);

        public Task<List<T>> QueryAsync<T>(string sql, object? parameters = null) =>
            Reader.ReadAsync((connection, transaction) => connection.Query<T>(sql, parameters, transaction).AsList(), Token);

        public ValueTask DisposeAsync()
        {
            Writer.Dispose();
            Reader.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
