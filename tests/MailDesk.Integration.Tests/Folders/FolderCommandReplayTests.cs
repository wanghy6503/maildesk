using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.ProtocolTesting.Replay;

namespace MailDesk.Integration.Tests.Folders;

/// <summary>
/// 資料夾與標籤管理送出的命令：CREATE、RENAME、DELETE 與之後取得單一資料夾的 LIST，以及伺服器回應的分類。
/// 以重播腳本重現 Dovecot 產生不了的情形（Gmail 的標籤、各種 NO 回應碼）；每個腳本都要求用戶端送出的每一行
/// 與腳本完全一致，所以沒有列在腳本中的命令一個都不能送出。
/// </summary>
public sealed class FolderCommandReplayTests
{
    private const string UserName = "alice@example.com";

    private const string Logout =
        """
        C: <tag> LOGOUT
        S: * BYE Logging out
        S: <tag> OK LOGOUT completed
        """;

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Creating_at_the_top_level_sends_create_and_reads_the_new_folder_back_with_list()
    {
        string script =
            SignIn("IMAP4rev1 UIDPLUS MOVE") +
            """
            C: <tag> CREATE Projects
            S: <tag> OK CREATE completed
            C: <tag> LIST "" Projects
            S: * LIST (\HasNoChildren) "/" Projects
            S: <tag> OK LIST completed

            """ +
            Logout;

        await RunAsync(script, async session =>
        {
            RemoteFolder created = await session.CreateFolderAsync(null, "Projects", _cancellationToken);

            Assert.Equal("Projects", created.Path);
            Assert.Equal('/', created.Delimiter);
            Assert.Equal(FolderTreatment.Synced, created.Treatment);
            Assert.Equal(CollectionRole.General, created.Role);
        });
    }

    [Fact]
    public async Task Creating_under_a_parent_uses_the_parent_path_and_its_delimiter()
    {
        string script =
            SignIn("IMAP4rev1 UIDPLUS MOVE") +
            """
            C: <tag> LIST "" Work
            S: * LIST (\HasNoChildren) "/" Work
            S: <tag> OK LIST completed
            C: <tag> CREATE Work/2024
            S: <tag> OK CREATE completed
            C: <tag> LIST "" Work/2024
            S: * LIST (\HasNoChildren) "/" Work/2024
            S: <tag> OK LIST completed

            """ +
            Logout;

        await RunAsync(script, async session =>
        {
            RemoteFolder created = await session.CreateFolderAsync("Work", "2024", _cancellationToken);

            Assert.Equal("Work/2024", created.Path);
        });
    }

    /// <summary>使用標籤的帳號以 CREATE 建立的是標籤：LIST 回來的項目以標籤處理。</summary>
    [Fact]
    public async Task On_gmail_creating_makes_a_label()
    {
        string script =
            SignIn("IMAP4rev1 X-GM-EXT-1 UIDPLUS MOVE") +
            """
            C: <tag> CREATE Receipts
            S: <tag> OK Success
            C: <tag> LIST "" Receipts
            S: * LIST (\HasNoChildren) "/" Receipts
            S: <tag> OK Success

            """ +
            Logout;

        await RunAsync(script, async session =>
        {
            RemoteFolder created = await session.CreateFolderAsync(null, "Receipts", _cancellationToken);

            Assert.Equal("Receipts", created.Path);
            Assert.Equal(FolderTreatment.Label, created.Treatment);
        });
    }

    /// <summary>Gmail 的標籤以同樣的 RENAME 與 DELETE 更名與刪除；刪除標籤只把郵件上的這個標籤去掉。</summary>
    [Fact]
    public async Task On_gmail_a_label_is_renamed_and_deleted_with_the_same_commands()
    {
        string script =
            SignIn("IMAP4rev1 X-GM-EXT-1 UIDPLUS MOVE") +
            """
            C: <tag> LIST "" Receipts
            S: * LIST (\HasNoChildren) "/" Receipts
            S: <tag> OK Success
            C: <tag> RENAME Receipts Invoices
            S: <tag> OK Success
            C: <tag> DELETE Invoices
            S: <tag> OK Success

            """ +
            Logout;

        await RunAsync(script, async session =>
        {
            RemoteFolder renamed = await session.RenameFolderAsync("Receipts", "Invoices", _cancellationToken);
            await session.DeleteFolderAsync(renamed.Path, _cancellationToken);

            Assert.Equal(FolderTreatment.Label, renamed.Treatment);
        });
    }

    /// <summary>
    /// 伺服器回應已經存在時視同成功：郵件程式庫不把帶有 <c>[ALREADYEXISTS]</c> 的 NO 當成失敗，
    /// 接著以 LIST 取得那個資料夾，使用者得到他要的資料夾。
    /// </summary>
    [Fact]
    public async Task An_existing_folder_counts_as_created_and_is_read_back_with_list()
    {
        string script =
            SignIn("IMAP4rev1 UIDPLUS MOVE") +
            """
            C: <tag> CREATE Projects
            S: <tag> NO [ALREADYEXISTS] Mailbox already exists
            C: <tag> LIST "" Projects
            S: * LIST (\HasNoChildren) "/" Projects
            S: <tag> OK LIST completed

            """ +
            Logout;

        await RunAsync(script, async session =>
        {
            RemoteFolder created = await session.CreateFolderAsync(null, "Projects", _cancellationToken);

            Assert.Equal("Projects", created.Path);
        });
    }

    /// <summary>更名之後郵件程式庫已經知道新的路徑，不再以 LIST 讀回。</summary>
    [Fact]
    public async Task Renaming_changes_only_the_last_segment()
    {
        string script =
            SignIn("IMAP4rev1 UIDPLUS MOVE") +
            """
            C: <tag> LIST "" Work/Q1
            S: * LIST (\HasNoChildren) "/" Work/Q1
            S: <tag> OK LIST completed
            C: <tag> LIST "" Work
            S: * LIST (\HasChildren) "/" Work
            S: <tag> OK LIST completed
            C: <tag> RENAME Work/Q1 Work/Q2
            S: <tag> OK RENAME completed

            """ +
            Logout;

        await RunAsync(script, async session =>
        {
            RemoteFolder renamed = await session.RenameFolderAsync("Work/Q1", "Q2", _cancellationToken);

            Assert.Equal("Work/Q2", renamed.Path);
        });
    }

    [Fact]
    public async Task Deleting_sends_delete_for_the_full_path()
    {
        string script =
            SignIn("IMAP4rev1 UIDPLUS MOVE") +
            """
            C: <tag> LIST "" Old
            S: * LIST (\HasNoChildren) "/" Old
            S: <tag> OK LIST completed
            C: <tag> DELETE Old
            S: <tag> OK DELETE completed

            """ +
            Logout;

        await RunAsync(script, session => session.DeleteFolderAsync("Old", _cancellationToken));
    }

    /// <summary>管理資料夾的命令被拒時的分類；呼叫端以回應碼分辨已經存在。</summary>
    public static TheoryData<string, string, MailErrorReason, string> Replies => new()
    {
        { "RENAME", "NO [ALREADYEXISTS] Mailbox already exists", MailErrorReason.CommandRejected, "RENAME NO [ALREADYEXISTS]" },
        { "RENAME", "NO [NONEXISTENT] Mailbox does not exist", MailErrorReason.FolderMissing, "RENAME NO [NONEXISTENT]" },
        { "DELETE", "NO [NONEXISTENT] Mailbox does not exist", MailErrorReason.FolderMissing, "DELETE NO [NONEXISTENT]" },
        { "DELETE", "NO [NOPERM] Permission denied", MailErrorReason.AccessBlocked, "DELETE NO [NOPERM]" },
        { "DELETE", "NO [CANNOT] Mailbox has children", MailErrorReason.CommandRejected, "DELETE NO [CANNOT]" },
        { "DELETE", "NO Mailbox has inferior hierarchical names", MailErrorReason.CommandRejected, "DELETE NO" },
        { "DELETE", "NO [SERVERBUG] Internal error", MailErrorReason.ServerFailure, "DELETE NO [SERVERBUG]" },
    };

    [Theory]
    [MemberData(nameof(Replies))]
    public async Task A_rejected_folder_command_is_classified_from_its_response_code(
        string command,
        string reply,
        MailErrorReason reason,
        string diagnostic)
    {
        string sent = command == "RENAME" ? "RENAME Old New" : "DELETE Old";
        string script =
            SignIn("IMAP4rev1 UIDPLUS MOVE") +
            """
            C: <tag> LIST "" Old
            S: * LIST (\HasNoChildren) "/" Old
            S: <tag> OK LIST completed

            """ +
            $"C: <tag> {sent}\nS: <tag> {reply}\n" +
            Logout;

        await RunAsync(script, async session =>
        {
            MailErrorException failure = await Assert.ThrowsAsync<MailErrorException>(() => command == "RENAME"
                ? session.RenameFolderAsync("Old", "New", _cancellationToken)
                : session.DeleteFolderAsync("Old", _cancellationToken));

            Assert.Equal(reason, failure.Error.Reason);
            Assert.Equal(diagnostic, failure.Error.Diagnostic);
            Assert.True(session.IsConnected);
        });
    }

    private static string SignIn(string capabilities) =>
        $"""
        S: * OK [CAPABILITY IMAP4rev1] Scripted server ready
        C: <tag> LOGIN alice@example.com <any>
        S: <tag> OK [CAPABILITY {capabilities}] Logged in
        C: <tag> LIST "" ""
        S: * LIST (\Noselect) "/" ""
        S: <tag> OK LIST completed
        C: <tag> LIST "" "INBOX"
        S: * LIST () "/" INBOX
        S: <tag> OK LIST completed

        """;

    /// <summary>連線到重播伺服器、執行 <paramref name="exercise"/>、登出，並確認用戶端的行為與腳本完全一致。</summary>
    private async Task RunAsync(string script, Func<ImapSession, Task> exercise)
    {
        await using ScriptedImapServer server = ScriptedImapServer.Start(ImapScript.Parse(script));
        ImapSession session = await ProtocolTestSupport.Imap(new TestCredentialSource("fictional-password"), ProtocolTestSupport.RedirectTo(server.Host, server.Port))
            .ConnectAsync(ProtocolTestSupport.PasswordSettings("imap.example.net", 993, UserName), _cancellationToken);
        await using (session)
        {
            await exercise(session);
        }

        await server.Completion;
    }
}
