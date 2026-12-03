using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.ProtocolTesting.Replay;

namespace MailDesk.Integration.Tests.Protocols;

/// <summary>
/// 伺服器特例的處理，以重播腳本重現容器做不到的行為：iCloud 不啟用 QRESYNC、Coremail 的 ID、UIDNEXT 缺少時的估計、
/// MESSAGELIMIT 與 <c>[MESSAGELIMIT]</c>、LIST 回應 NO 與 BYE、不使用標籤的帳號的虛擬資料夾與重複的路徑。
/// 以收信主機判定的特例在設定中寫真實的主機名稱，連線則導向本機的重播伺服器。
/// </summary>
public sealed class ImapQuirkReplayTests
{
    private const string UserName = "alice@example.com";

    private const string Logout =
        """
        C: <tag> LOGOUT
        S: * BYE Logging out
        S: <tag> OK LOGOUT completed
        """;

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("imap.mail.me.com", false)]
    [InlineData("p07-imap.mail.me.com", false)]
    [InlineData("imap.example.com", true)]
    public async Task Qresync_is_enabled_except_on_icloud_where_only_condstore_is_used(string incomingHost, bool enabled)
    {
        string script =
            SignIn("IMAP4rev1 ENABLE CONDSTORE QRESYNC") +
            (enabled ? "C: <tag> ENABLE QRESYNC CONDSTORE\nS: * ENABLED QRESYNC CONDSTORE\nS: <tag> OK ENABLE completed\n" : string.Empty) +
            Logout;

        ImapSession session = await ConnectAsync(script, incomingHost, async s =>
        {
            Assert.Equal(enabled, s.Capabilities.QResync);
            Assert.True(s.Capabilities.CondStore);
            Assert.Equal(!enabled, s.Quirks.DisableQuickResync);
            await Task.CompletedTask;
        });

        Assert.False(session.IsConnected);
    }

    [Theory]
    [InlineData("* OK [CAPABILITY IMAP4rev1 ID] Coremail System IMap Server Ready(10.0.0.1)", true)]
    [InlineData("* OK [CAPABILITY IMAP4rev1 ID] IMAP server ready", false)]
    public async Task Only_coremail_gets_an_id_command_after_sign_in(string greeting, bool sendsId)
    {
        string script =
            $"""
            S: {greeting}
            C: <tag> LOGIN alice@example.com <any>
            S: <tag> OK [CAPABILITY IMAP4rev1 ID] Logged in
            C: <tag> LIST "" ""
            S: * LIST (\Noselect) "/" ""
            S: <tag> OK LIST completed
            C: <tag> LIST "" "INBOX"
            S: * LIST () "/" INBOX
            S: <tag> OK LIST completed

            """ +
            (sendsId ? "C: <tag> ID (\"name\" \"MailDesk\" \"version\" <any>)\nS: * ID (\"name\" \"Coremail\")\nS: <tag> OK ID completed\n" : string.Empty) +
            Logout;

        await ConnectAsync(script, "imap.example.net", async s =>
        {
            Assert.Equal(sendsId, s.Quirks.SendClientId);
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task A_missing_uidnext_is_estimated_from_the_highest_uid_found_with_esearch_and_a_zero_highestmodseq_is_no_baseline()
    {
        string script =
            SignIn("IMAP4rev1 ESEARCH") +
            """
            C: <tag> EXAMINE INBOX
            S: * FLAGS (\Answered \Flagged \Deleted \Seen \Draft)
            S: * 3 EXISTS
            S: * OK [UIDVALIDITY 5] UIDs valid
            S: <tag> OK [READ-ONLY] EXAMINE completed
            C: <tag> UID SEARCH RETURN (MAX) ALL
            S: * ESEARCH (TAG "<tag>") UID MAX 17
            S: <tag> OK SEARCH completed
            C: <tag> NOOP
            S: <tag> OK NOOP completed
            C: <tag> LIST "" Archive
            S: * LIST () "/" Archive
            S: <tag> OK LIST completed
            C: <tag> EXAMINE Archive
            S: * 0 EXISTS
            S: * OK [UIDVALIDITY 6] UIDs valid
            S: * OK [UIDNEXT 0] Predicted next UID
            S: * OK [HIGHESTMODSEQ 0] Highest
            S: <tag> OK [READ-ONLY] EXAMINE completed

            """ +
            Logout;

        await ConnectAsync(script, "imap.example.net", async s =>
        {
            Assert.Equal(new FolderServerState(5, 18, true, null, 3, null), await s.ExamineAsync("INBOX", _cancellationToken));
            Assert.Equal(new FolderServerState(6, 1, true, null, 0, null), await s.ExamineAsync("Archive", _cancellationToken));
        });
    }

    [Fact]
    public async Task Without_esearch_a_missing_uidnext_is_estimated_from_the_uid_of_the_last_message_on_coremail()
    {
        string script =
            """
            S: * OK [CAPABILITY IMAP4rev1 ID] Coremail System IMap Server Ready
            C: <tag> LOGIN alice@example.com <any>
            S: <tag> OK [CAPABILITY IMAP4rev1 ID] Logged in
            C: <tag> LIST "" ""
            S: * LIST (\Noselect) "/" ""
            S: <tag> OK LIST completed
            C: <tag> LIST "" "INBOX"
            S: * LIST () "/" INBOX
            S: <tag> OK LIST completed
            C: <tag> ID ("name" "MailDesk" "version" <any>)
            S: * ID NIL
            S: <tag> OK ID completed
            C: <tag> EXAMINE INBOX
            S: * 3 EXISTS
            S: * OK [UIDVALIDITY 5] UIDs valid
            S: <tag> OK [READ-ONLY] EXAMINE completed
            C: <tag> FETCH 3 UID
            S: * 3 FETCH (UID 17)
            S: <tag> OK FETCH completed

            """ +
            Logout;

        await ConnectAsync(script, "imap.example.net", async s =>
        {
            FolderServerState state = await s.ExamineAsync("INBOX", _cancellationToken);
            Assert.Equal(18u, state.UidNext);
            Assert.True(state.UidNextEstimated);
        });
    }

    [Fact]
    public async Task Message_limit_bounds_ranges_and_partial_responses_are_marked_incomplete()
    {
        string script =
            SignIn("IMAP4rev1 ESEARCH MESSAGELIMIT=1000") +
            """
            C: <tag> EXAMINE INBOX
            S: * 5 EXISTS
            S: * OK [UIDVALIDITY 5] UIDs valid
            S: * OK [UIDNEXT 6] Predicted next UID
            S: <tag> OK [READ-ONLY] EXAMINE completed

            # 伺服器只處理了範圍的一部分（UID 最大的三封）
            C: <tag> UID FETCH 1:5 (UID FLAGS)
            S: * 5 FETCH (UID 5 FLAGS ())
            S: * 4 FETCH (UID 4 FLAGS (\Seen))
            S: * 3 FETCH (UID 3 FLAGS ())
            S: <tag> OK [MESSAGELIMIT 3 3] FETCH completed with 3 partial results

            # 伺服器完全不處理
            C: <tag> UID FETCH 1:5 (UID FLAGS)
            S: <tag> NO [MESSAGELIMIT 1000] FETCH exceeds the maximum 1000-message limit

            # 部分結果以未經請求的 NO 告知，命令本身以 OK 結束
            C: <tag> UID FETCH 1:5 (UID FLAGS)
            S: * 5 FETCH (UID 5 FLAGS ())
            S: * NO [MESSAGELIMIT 1000 5] FETCH completed with partial results
            S: <tag> OK [EXPUNGEISSUED] Some messages were also expunged

            C: <tag> UID SEARCH RETURN (ALL) UID 1:5
            S: * ESEARCH (TAG "<tag>") UID ALL 3:5
            S: <tag> OK [MESSAGELIMIT 3 3] SEARCH completed with 3 partial results

            # 沒有回應碼的完整回應
            C: <tag> UID FETCH 1:5 (UID FLAGS)
            S: * 1 FETCH (UID 1 FLAGS ())
            S: * 5 FETCH (UID 5 FLAGS ())
            S: <tag> OK FETCH completed

            """ +
            Logout;

        await ConnectAsync(script, "imap.mail.yahoo.com", async s =>
        {
            Assert.Equal(1000u, s.Capabilities.MessageLimit);
            Assert.True(s.Quirks.UnreliableCopyUid);
            await s.ExamineAsync("INBOX", _cancellationToken);
            await Assert.ThrowsAsync<ArgumentException>(() => s.FetchFlagsAsync(new UidRange(1, 1001), cancellationToken: _cancellationToken));

            FetchResult<FlagSummary> partial = await s.FetchFlagsAsync(new UidRange(1, 5), cancellationToken: _cancellationToken);
            Assert.False(partial.IsComplete);
            Assert.True(partial.MessageLimitReached);
            Assert.Null(partial.Error);
            Assert.Equal([3u, 4u, 5u], partial.Items.Select(i => i.Uid));
            Assert.Throws<InvalidOperationException>(() => partial.ExistingUids);

            FetchResult<FlagSummary> refused = await s.FetchFlagsAsync(new UidRange(1, 5), cancellationToken: _cancellationToken);
            Assert.True(refused.MessageLimitReached);
            Assert.Equal(MailErrorReason.ServerFailure, refused.Error?.Reason);
            Assert.Equal("FETCH NO [MESSAGELIMIT]", refused.Error?.Diagnostic);
            Assert.Empty(refused.Items);
            Assert.True(s.IsConnected);

            FetchResult<FlagSummary> untagged = await s.FetchFlagsAsync(new UidRange(1, 5), cancellationToken: _cancellationToken);
            Assert.True(untagged.MessageLimitReached);
            Assert.Null(untagged.Error);

            MailErrorException search = await Assert.ThrowsAsync<MailErrorException>(() => s.SearchExistingAsync(new UidRange(1, 5), _cancellationToken));
            Assert.Equal(MailErrorReason.ServerFailure, search.Error.Reason);
            Assert.Equal("SEARCH OK [MESSAGELIMIT]", search.Error.Diagnostic);
            Assert.True(s.IsConnected);

            FetchResult<FlagSummary> complete = await s.FetchFlagsAsync(new UidRange(1, 5), cancellationToken: _cancellationToken);
            Assert.True(complete.IsComplete);
            Assert.Equal([1u, 5u], complete.ExistingUids.Order());
        });
    }

    [Fact]
    public async Task List_answered_with_no_is_a_temporary_server_error_and_bye_is_a_lost_connection()
    {
        string script =
            SignIn("IMAP4rev1") +
            """
            C: <tag> LIST "" "*"
            S: <tag> NO LIST failed
            C: <tag> EXAMINE INBOX
            S: * BYE Session invalidated - AccessTokenExpired
            """;

        ImapSession session = await ConnectAsync(script, "outlook.office365.com", async s =>
        {
            MailErrorException list = await Assert.ThrowsAsync<MailErrorException>(() => s.ListFoldersAsync(_cancellationToken));
            Assert.Equal(MailErrorReason.ServerUnavailable, list.Error.Reason);
            Assert.Equal(MailErrorCategory.Server, list.Error.Category);
            Assert.Equal("LIST NO", list.Error.Diagnostic);
            Assert.True(s.IsConnected);

            MailErrorException bye = await Assert.ThrowsAsync<MailErrorException>(() => s.ExamineAsync("INBOX", _cancellationToken));
            Assert.Equal(MailErrorReason.ConnectionLost, bye.Error.Reason);
            Assert.Equal(MailErrorCategory.Network, bye.Error.Category);
            Assert.False(s.IsConnected);
        });

        Assert.False(session.IsConnected);
    }

    [Fact]
    public async Task Folder_accounts_skip_virtual_and_unselectable_folders_merge_duplicates_and_keep_envelope_groups()
    {
        string script =
            SignIn("IMAP4rev1 CHILDREN") +
            """
            C: <tag> LIST "" "*"
            S: * LIST (\HasNoChildren) "/" INBOX
            S: * LIST (\HasNoChildren \All) "/" "All Mail"
            S: * LIST (\HasNoChildren \Flagged) "/" Starred
            S: * LIST (\HasNoChildren) "/" "Sent Items"
            S: * LIST (\HasNoChildren) "/" Archive
            S: * LIST (\HasNoChildren \Archive) "/" Archive
            S: * LIST (\Noselect \HasChildren) "/" Old
            S: * LIST (\HasNoChildren) "/" Old/Projects
            S: * LIST (\NonExistent) "/" Gone
            S: * LIST (\HasNoChildren \Trash) "/" "Deleted Items"
            S: <tag> OK LIST completed
            C: <tag> EXAMINE INBOX
            S: * 1 EXISTS
            S: * OK [UIDVALIDITY 5] UIDs valid
            S: * OK [UIDNEXT 2] Predicted next UID
            S: <tag> OK [READ-ONLY] EXAMINE completed
            C: <tag> UID FETCH 1 (UID FLAGS INTERNALDATE RFC822.SIZE ENVELOPE BODYSTRUCTURE BODY.PEEK[HEADER.FIELDS (LIST-UNSUBSCRIBE LIST-UNSUBSCRIBE-POST REFERENCES)])
            S: * 1 FETCH (UID 1 FLAGS () INTERNALDATE "02-Dec-2026 08:30:00 +0800" RFC822.SIZE 300 ENVELOPE ("Wed, 02 Dec 2026 08:30:00 +0800" "Team notice" (("Carol" NIL "carol" "example.net")) NIL NIL ((NIL NIL "team" NIL)(NIL NIL "bob" "example.org")("Dan" NIL "dan" "example.org")(NIL NIL NIL NIL)("Alice" NIL "alice" "example.com")) NIL NIL NIL "<notice-1@example.net>") BODYSTRUCTURE ("TEXT" "PLAIN" ("CHARSET" "UTF-8") NIL NIL "8BIT" 40 2 NIL NIL NIL NIL) BODY[HEADER.FIELDS (LIST-UNSUBSCRIBE LIST-UNSUBSCRIBE-POST REFERENCES)] {2}
            S|
            S|
            S: )
            S: <tag> OK FETCH completed

            """ +
            Logout;

        await ConnectAsync(script, "imap.example.net", async s =>
        {
            FolderListing listing = await s.ListFoldersAsync(_cancellationToken);
            Assert.False(listing.UsesLabels);
            Assert.Equal(
                [
                    ("INBOX", FolderTreatment.Synced, CollectionRole.Inbox),
                    ("All Mail", FolderTreatment.Ignored, CollectionRole.General),
                    ("Starred", FolderTreatment.Ignored, CollectionRole.General),
                    ("Sent Items", FolderTreatment.Synced, CollectionRole.Sent),
                    ("Archive", FolderTreatment.Synced, CollectionRole.Archive),
                    ("Old/Projects", FolderTreatment.Synced, CollectionRole.General),
                    ("Deleted Items", FolderTreatment.Synced, CollectionRole.Trash),
                ],
                listing.Folders.Select(f => (f.Path, f.Treatment, f.Role)));
            Assert.All(listing.Folders, f => Assert.Null(f.Status));

            await s.ExamineAsync("INBOX", _cancellationToken);
            FetchResult<FullMessageSummary> fetched = await s.FetchSummariesAsync(new UidRange(1, 1), _cancellationToken);
            ImapEnvelope envelope = fetched.Items.Single().Envelope!;
            Assert.Equal(
                [new EnvelopeAddress(null, "bob@example.org", "team"), new EnvelopeAddress("Dan", "dan@example.org", "team"), new EnvelopeAddress("Alice", "alice@example.com")],
                envelope.To);
            Assert.Equal("notice-1@example.net", envelope.MessageId);
            Assert.Equal(new DateTimeOffset(2026, 12, 2, 8, 30, 0, TimeSpan.FromHours(8)), envelope.Date);
        });
    }

    /// <summary>以明文 LOGIN 登入、沒有 NAMESPACE 的伺服器：MailKit 登入後以 <c>LIST "" ""</c> 與 <c>LIST "" "INBOX"</c> 探索。</summary>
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

    /// <summary>
    /// 連線到重播伺服器（設定中是 <paramref name="incomingHost"/>，特例以它判定），執行 <paramref name="exercise"/>，
    /// 結束時登出（連線還能用時），並確認用戶端的行為與腳本完全一致。
    /// </summary>
    private async Task<ImapSession> ConnectAsync(string script, string incomingHost, Func<ImapSession, Task> exercise)
    {
        await using ScriptedImapServer server = ScriptedImapServer.Start(ImapScript.Parse(script));
        ImapSession session = await ProtocolTestSupport.Imap(new TestCredentialSource("fictional-password"), ProtocolTestSupport.RedirectTo(server.Host, server.Port))
            .ConnectAsync(ProtocolTestSupport.PasswordSettings(incomingHost, 993, UserName), _cancellationToken);
        await using (session)
        {
            await exercise(session);
        }

        await server.Completion;
        return session;
    }
}
