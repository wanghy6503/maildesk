using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.ProtocolTesting.Replay;

namespace MailDesk.Integration.Tests.Operations;

/// <summary>
/// 寫入類命令的逐字內容與伺服器回應，以重播腳本重現容器做不到的情形：Gmail 的 X-GM-LABELS、
/// 伺服器把 SELECT 降級成唯讀，以及寫入命令的各種 NO 與 BAD 回應碼經由失敗政策得到的處理。
/// 每個腳本都要求用戶端送出的每一行與腳本完全一致，所以沒有列在腳本中的命令一個都不能送出。
/// </summary>
public sealed class ImapWriteReplayTests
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
    public async Task Gmail_labels_are_changed_one_at_a_time_with_x_gm_labels_in_all_mail_and_the_inbox_is_the_system_label()
    {
        string script =
            SignIn("IMAP4rev1 X-GM-EXT-1 UIDPLUS MOVE") +
            """
            C: <tag> LIST "" "[Gmail]/All Mail"
            S: * LIST (\All \HasNoChildren) "/" "[Gmail]/All Mail"
            S: <tag> OK LIST completed
            C: <tag> LIST "" "[Gmail]"
            S: * LIST (\HasChildren \Noselect) "/" "[Gmail]"
            S: <tag> OK LIST completed

            """ +
            SelectFolder("\"[Gmail]/All Mail\"") +
            """
            C: <tag> UID STORE 5,7 +X-GM-LABELS.SILENT (\Inbox)
            S: <tag> OK Success
            C: <tag> UID STORE 5 -X-GM-LABELS.SILENT (&XAhoSA-)
            S: <tag> OK Success
            C: <tag> UID STORE 7:9 +X-GM-LABELS.SILENT (Receipts)
            S: <tag> OK Success
            C: <tag> UID STORE 9 +X-GM-LABELS.SILENT ("Work/Q1 plan")
            S: <tag> OK Success

            """ +
            Logout;

        await RunAsync(script, async session =>
        {
            await session.SelectAsync("[Gmail]/All Mail", _cancellationToken);
            await session.StoreLabelAsync([7, 5], "\\Inbox", true, _cancellationToken);
            await session.StoreLabelAsync([5], "專案", false, _cancellationToken);
            await session.StoreLabelAsync([9, 8, 7], "Receipts", true, _cancellationToken);
            await session.StoreLabelAsync([9], "Work/Q1 plan", true, _cancellationToken);
        });
    }

    [Fact]
    public async Task A_folder_the_server_only_opens_read_only_fails_as_blocked_access_before_any_write_is_sent()
    {
        string script =
            SignIn("IMAP4rev1 UIDPLUS MOVE") +
            """
            C: <tag> LIST "" Shared
            S: * LIST () "/" Shared
            S: <tag> OK LIST completed
            C: <tag> SELECT Shared
            S: * 2 EXISTS
            S: * OK [UIDVALIDITY 3] UIDs valid
            S: * OK [UIDNEXT 5] Predicted next UID
            S: <tag> OK [READ-ONLY] SELECT completed

            """ +
            Logout;

        await RunAsync(script, async session =>
        {
            MailErrorException failure = await Assert.ThrowsAsync<MailErrorException>(() => session.SelectAsync("Shared", _cancellationToken));

            Assert.Equal(MailErrorReason.AccessBlocked, failure.Error.Reason);
            Assert.Equal("SELECT [READ-ONLY]", failure.Error.Diagnostic);
            Assert.Equal(OperationReasons.FolderReadOnly, OperationFailurePolicy.Decide(failure.Error, 0).Failure.Reason);
            Assert.Throws<InvalidOperationException>(() => { _ = session.StoreFlagAsync([1], ImapFlagSet.Seen, true, _cancellationToken); });
        });
    }

    /// <summary>寫入命令的回應，與它在操作的失敗政策中得到的處理（第一次嘗試）。</summary>
    public static TheoryData<string, string, MailErrorReason, OperationFailureAction, string> WriteReplies => new()
    {
        { "UID STORE 3 +FLAGS.SILENT (\\Seen)", "NO [NOPERM] Permission denied", MailErrorReason.AccessBlocked, OperationFailureAction.Fail, OperationReasons.FolderReadOnly },
        { "UID COPY 3 Archive", "NO [OVERQUOTA] Quota exceeded", MailErrorReason.ServerFailure, OperationFailureAction.Fail, OperationReasons.OverQuota },
        { "UID MOVE 3 Archive", "NO [TRYCREATE] Mailbox does not exist", MailErrorReason.FolderMissing, OperationFailureAction.Fail, nameof(MailErrorReason.FolderMissing) },
        { "UID MOVE 3 Archive", "NO [NONEXISTENT] Mailbox does not exist", MailErrorReason.FolderMissing, OperationFailureAction.Fail, nameof(MailErrorReason.FolderMissing) },
        { "UID EXPUNGE 3", "NO [SERVERBUG] Internal error", MailErrorReason.ServerFailure, OperationFailureAction.RetryWithBackoff, nameof(MailErrorReason.ServerFailure) },
        { "UID STORE 3 +FLAGS.SILENT (\\Seen)", "BAD Error in IMAP command", MailErrorReason.CommandRejected, OperationFailureAction.RetryOnNewConnection, nameof(MailErrorReason.CommandRejected) },
        { "UID MOVE 3 Archive", "NO [UNAVAILABLE] Try again later", MailErrorReason.ServerUnavailable, OperationFailureAction.LeavePending, nameof(MailErrorReason.ServerUnavailable) },
    };

    [Theory]
    [MemberData(nameof(WriteReplies))]
    public async Task A_failed_write_command_is_classified_from_its_response_code_and_handled_by_the_operation_policy(
        string command,
        string reply,
        MailErrorReason reason,
        OperationFailureAction action,
        string recorded)
    {
        string target = command.Contains("Archive", StringComparison.Ordinal)
            ? "C: <tag> LIST \"\" Archive\nS: * LIST () \"/\" Archive\nS: <tag> OK LIST completed\n"
            : string.Empty;
        string script =
            SignIn("IMAP4rev1 UIDPLUS MOVE") +
            SelectFolder("INBOX") +
            target +
            $"C: <tag> {command}\nS: <tag> {reply}\n" +
            Logout;

        await RunAsync(script, async session =>
        {
            await session.SelectAsync("INBOX", _cancellationToken);
            MailErrorException failure = await Assert.ThrowsAsync<MailErrorException>(() => command switch
            {
                _ when command.StartsWith("UID STORE", StringComparison.Ordinal) => session.StoreFlagAsync([3], ImapFlagSet.Seen, true, _cancellationToken),
                _ when command.StartsWith("UID COPY", StringComparison.Ordinal) => session.CopyAsync([3], "Archive", _cancellationToken),
                _ when command.StartsWith("UID MOVE", StringComparison.Ordinal) => session.MoveAsync([3], "Archive", _cancellationToken),
                _ => session.ExpungeAsync([3u], _cancellationToken),
            });
            OperationFailureDecision decision = OperationFailurePolicy.Decide(failure.Error, 0);

            Assert.Equal(reason, failure.Error.Reason);
            Assert.Equal(action, decision.Action);
            Assert.Equal(recorded, decision.Failure.Reason);
            Assert.True(session.IsConnected);
        });
    }

    [Fact]
    public async Task Without_move_or_uidplus_the_unsafe_commands_are_refused_before_anything_is_sent()
    {
        string script = SignIn("IMAP4rev1") + SelectFolder("INBOX") + Logout;

        await RunAsync(script, async session =>
        {
            await session.SelectAsync("INBOX", _cancellationToken);

            Assert.False(session.Capabilities.Move);
            Assert.False(session.Capabilities.UidPlus);
            Assert.Throws<InvalidOperationException>(() => { _ = session.MoveAsync([3], "Archive", _cancellationToken); });
            Assert.Throws<InvalidOperationException>(() => { _ = session.CopyAsync([3], "Archive", _cancellationToken); });
            Assert.Throws<InvalidOperationException>(() => { _ = session.ExpungeAsync([3u], _cancellationToken); });
            Assert.Throws<InvalidOperationException>(() => { _ = session.ExpungeAsync(new UidRange(1, 3), _cancellationToken); });
        });
    }

    [Fact]
    public async Task A_large_set_of_scattered_uids_is_split_into_commands_that_each_stay_under_eight_thousand_bytes()
    {
        // 每隔一個 UID 取一個，無法壓縮成區間：6,000 個 UID 的寫法遠超過一個命令的上限
        uint[] uids = [.. Enumerable.Range(0, 6000).Select(i => (uint)(100_000 + (i * 2)))];
        IReadOnlyList<IReadOnlyList<UidRange>> chunks = UidSets.Split(UidSets.Compress(uids), UidSets.MaxSetLength, null);
        string script =
            SignIn("IMAP4rev1 UIDPLUS MOVE") +
            SelectFolder("INBOX") +
            string.Concat(chunks.Select(chunk => $"C: <tag> UID STORE {UidSets.Format(chunk)} +FLAGS.SILENT (\\Flagged)\nS: <tag> OK STORE completed\n")) +
            Logout;

        await RunAsync(script, async session =>
        {
            await session.SelectAsync("INBOX", _cancellationToken);
            await session.StoreFlagAsync(uids, ImapFlagSet.Flagged, true, _cancellationToken);
        });

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk => Assert.True($"A0001 UID STORE {UidSets.Format(chunk)} +FLAGS.SILENT (\\Flagged)\r\n".Length < 8000));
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

    /// <summary>以讀寫開啟資料夾（用戶端已經以 LIST 取得它）。</summary>
    private static string SelectFolder(string quotedPath) =>
        $"""
        C: <tag> SELECT {quotedPath}
        S: * FLAGS (\Answered \Flagged \Draft \Deleted \Seen)
        S: * OK [PERMANENTFLAGS (\Answered \Flagged \Draft \Deleted \Seen \*)] Flags permitted
        S: * 9 EXISTS
        S: * OK [UIDVALIDITY 11] UIDs valid
        S: * OK [UIDNEXT 200000] Predicted next UID
        S: <tag> OK [READ-WRITE] SELECT completed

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
