using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailService = MailDesk.Core.Accounts.MailService;

namespace MailDesk.Integration.Tests.Protocols;

/// <summary>
/// IMAP 配接器對真實 Dovecot 的行為（經過故障注入代理）：連線與驗證、能力、列出資料夾、開啟資料夾與狀態、
/// 旗標與完整摘要、存在的 UID 與數量、未經請求的刪除與旗標變更、抓取途中斷線。
/// </summary>
public sealed class ImapSessionDovecotTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Password_sign_in_enables_qresync_and_reports_the_capabilities_announced_after_authentication()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();

        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);

        Assert.True(session.IsConnected);
        Assert.Equal(
            new ServerCapabilities { CondStore = true, QResync = true, ESearch = true, Idle = true, ListStatus = true, Preview = true, Move = true, UidPlus = true },
            session.Capabilities);
        Assert.Equal(ServerQuirks.None, session.Quirks);
        IReadOnlyList<string> commands = proxy.Transcript.CommandsAfterLogin(1);
        Assert.Contains("ENABLE QRESYNC CONDSTORE", commands);
        Assert.DoesNotContain(commands, c => c.StartsWith("ID", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Hidden_qresync_leaves_condstore_and_sends_no_enable()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("QRESYNC");

        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);

        Assert.True(session.Capabilities.CondStore);
        Assert.False(session.Capabilities.QResync);
        Assert.DoesNotContain(proxy.Transcript.ClientCommands(1), c => c.StartsWith("ENABLE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Hidden_extensions_are_reported_as_missing()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("QRESYNC", "CONDSTORE", "ESEARCH", "IDLE", "LIST-STATUS", "PREVIEW", "MOVE", "UIDPLUS");

        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);

        Assert.Equal(new ServerCapabilities(), session.Capabilities);
    }

    [Fact]
    public async Task Wrong_password_is_credential_rejected_and_the_credential_is_handed_back()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        var credentials = new TestCredentialSource("not-the-password");

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() =>
            ProtocolTestSupport.Imap(credentials).ConnectAsync(ProtocolTestSupport.PasswordSettings(proxy.Host, proxy.Port, account.UserName), _cancellationToken));

        Assert.Equal(MailErrorReason.CredentialRejected, error.Error.Reason);
        Assert.Equal("AUTHENTICATE NO [AUTHENTICATIONFAILED]", error.Error.Diagnostic);
        (MailService service, MailCredential credential) = Assert.Single(credentials.Rejected);
        Assert.Equal(MailService.Incoming, service);
        Assert.IsType<PasswordCredential>(credential);
        Assert.DoesNotContain("not-the-password", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Folder_listing_includes_unsubscribed_folders_with_roles_and_list_status()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", 3, _cancellationToken);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.CreateFolderAsync("Clients/North", _cancellationToken);
            await seeder.CreateFolderAsync("專案", _cancellationToken);
        }

        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);

        FolderListing listing = await session.ListFoldersAsync(_cancellationToken);

        Assert.False(listing.UsesLabels);
        Dictionary<string, RemoteFolder> folders = listing.Folders.ToDictionary(f => f.Path);
        Assert.Equal(
            ["Archive", "Clients", "Clients/North", "Drafts", "INBOX", "Junk", "Sent", "Trash", "專案"],
            folders.Keys.Order(StringComparer.Ordinal));
        Assert.All(listing.Folders, f => Assert.Equal(FolderTreatment.Synced, f.Treatment));
        Assert.All(listing.Folders, f => Assert.Equal('/', f.Delimiter));
        Assert.Equal(CollectionRole.Inbox, folders["INBOX"].Role);
        Assert.Equal(CollectionRole.Drafts, folders["Drafts"].Role);
        Assert.Equal(CollectionRole.Sent, folders["Sent"].Role);
        Assert.Equal(CollectionRole.Archive, folders["Archive"].Role);
        Assert.Equal(CollectionRole.Junk, folders["Junk"].Role);
        Assert.Equal(CollectionRole.Trash, folders["Trash"].Role);
        Assert.Equal(CollectionRole.General, folders["Clients/North"].Role);
        FolderState inbox = await account.StateAsync("INBOX", _cancellationToken);
        FolderServerState inboxStatus = Assert.IsType<FolderServerState>(folders["INBOX"].Status);
        Assert.Equal(inbox.UidValidity, inboxStatus.UidValidity);
        Assert.Equal(inbox.UidNext, inboxStatus.UidNext);
        Assert.Equal(3, inboxStatus.Count);
        Assert.Equal(3, inboxStatus.Unseen);
        Assert.False(inboxStatus.UidNextEstimated);

        // 列出所有資料夾而不只訂閱的；狀態由同一個 LIST 命令取得，沒有另外的 STATUS
        string list = Assert.Single(proxy.Transcript.ClientCommands(1), c => c.StartsWith("LIST \"\" \"*\"", StringComparison.Ordinal));
        Assert.Contains("STATUS (", list, StringComparison.Ordinal);
        Assert.DoesNotContain(proxy.Transcript.ClientCommands(1), c => c.StartsWith("LIST (SUBSCRIBED)", StringComparison.Ordinal) || c.StartsWith("LSUB", StringComparison.Ordinal) || c.StartsWith("STATUS", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_list_status_the_listing_has_no_status_and_sends_no_status_commands()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("LIST-STATUS");
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);

        FolderListing listing = await session.ListFoldersAsync(_cancellationToken);

        Assert.All(listing.Folders, f => Assert.Null(f.Status));
        Assert.DoesNotContain(proxy.Transcript.ClientCommands(1), c => c.StartsWith("STATUS", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Examine_reports_the_folder_state_and_a_first_condstore_open_of_an_append_only_mailbox_has_no_modseq_baseline()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", 3, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);

        FolderServerState first = await session.ExamineAsync("INBOX", _cancellationToken);
        FolderServerState second = await session.ExamineAsync("INBOX", _cancellationToken);

        FolderState server = await account.StateAsync("INBOX", _cancellationToken);
        Assert.Equal(server.UidValidity, first.UidValidity);
        Assert.Equal(4u, first.UidNext);
        Assert.False(first.UidNextEstimated);
        Assert.Equal(3, first.Count);
        Assert.Null(first.Unseen);

        // Dovecot 第一次以 CONDSTORE 開啟只被 APPEND 過的信箱時不回傳 HIGHESTMODSEQ：以 null（沒有基準）回報，不是 0
        Assert.Null(first.HighestModSeq);
        Assert.NotNull(second.HighestModSeq);
        Assert.Equal("INBOX", session.ExaminedFolder);

        // 開啟資料夾一律以 EXAMINE；已有開啟的資料夾時先送 NOOP
        IReadOnlyList<string> commands = proxy.Transcript.CommandsAfterLogin(1);
        int firstExamine = commands.ToList().FindIndex(c => c.StartsWith("EXAMINE INBOX", StringComparison.Ordinal));
        Assert.Equal(["EXAMINE INBOX (CONDSTORE)", "NOOP", "EXAMINE INBOX (CONDSTORE)"], commands.Skip(firstExamine).Take(3));
        Assert.DoesNotContain(commands, c => c.StartsWith("SELECT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Status_reports_several_folders_and_a_missing_folder_only_fails_its_own_entry()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 2, _cancellationToken);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AddFlagsAsync("INBOX", [uids[0]], MessageFlags.Seen, _cancellationToken);
        }

        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);

        IReadOnlyList<FolderStatus> statuses = await session.GetStatusAsync(["INBOX", "Missing", "Archive"], _cancellationToken);

        Assert.Equal(["INBOX", "Missing", "Archive"], statuses.Select(s => s.Path));
        FolderServerState inbox = Assert.IsType<FolderServerState>(statuses[0].State);
        Assert.Equal(2, inbox.Count);
        Assert.Equal(1, inbox.Unseen);
        Assert.Equal(3u, inbox.UidNext);
        Assert.NotNull(inbox.HighestModSeq);
        Assert.Null(statuses[1].State);
        Assert.Equal(MailErrorReason.FolderMissing, statuses[1].Error?.Reason);
        Assert.Equal(0, statuses[2].State?.Count);
        Assert.True(session.IsConnected);

        // 開啟中的資料夾在清單中時，先以 NOOP 讓伺服器送出累積的變化
        IReadOnlyList<string> commands = proxy.Transcript.CommandsAfterLogin(1);
        int noop = commands.ToList().LastIndexOf("NOOP");
        Assert.StartsWith("STATUS INBOX (", commands[noop + 1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Flag_summaries_of_a_range_report_flags_modseq_and_the_existing_uids()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync(
            "INBOX",
            [
                new TestMessageBuilder(1).WithFlags(MessageFlags.Seen).Build(),
                new TestMessageBuilder(2).WithFlags(MessageFlags.Flagged | MessageFlags.Answered).Build(),
                new TestMessageBuilder(3).Build(),
            ],
            _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);

        FetchResult<FlagSummary> result = await session.FetchFlagsAsync(new UidRange(1, 10), cancellationToken: _cancellationToken);

        Assert.True(result.IsComplete);
        Assert.Equal([1u, 2u, 3u], result.ExistingUids.Order());
        Assert.Equal([ImapFlagSet.Seen, ImapFlagSet.Flagged | ImapFlagSet.Answered, ImapFlagSet.None], result.Items.Select(i => i.Flags));
        Assert.All(result.Items, i => Assert.NotNull(i.ModSeq));
        Assert.All(result.Items, i => Assert.Null(i.Labels));
        Assert.Contains("UID FETCH 1:10 (UID FLAGS MODSEQ)", proxy.Transcript.ClientCommands(1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Changed_since_returns_only_changed_messages_and_vanished_uids_only_with_qresync(bool quickResync)
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 5, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        if (!quickResync)
        {
            proxy.HideCapabilities("QRESYNC");
        }

        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);
        FolderServerState baseline = await session.ExamineAsync("INBOX", _cancellationToken);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AddFlagsAsync("INBOX", [uids[1]], MessageFlags.Seen, _cancellationToken);
            await seeder.ExpungeAsync("INBOX", [uids[3]], _cancellationToken);
        }

        await session.ExamineAsync("INBOX", _cancellationToken);
        FetchResult<FlagSummary> result = await session.FetchFlagsAsync(new UidRange(1, 5), baseline.HighestModSeq, _cancellationToken);

        Assert.True(result.IsComplete);
        FlagSummary changed = Assert.Single(result.Items);
        Assert.Equal(uids[1].Id, changed.Uid);
        Assert.Equal(ImapFlagSet.Seen, changed.Flags);
        Assert.Equal(quickResync ? [uids[3].Id] : [], result.Vanished);
        Assert.Throws<InvalidOperationException>(() => result.ExistingUids);
        string fetch = Assert.Single(proxy.Transcript.ClientCommands(1), c => c.StartsWith("UID FETCH", StringComparison.Ordinal));
        Assert.Equal($"UID FETCH 1:5 (UID FLAGS MODSEQ) (CHANGEDSINCE {baseline.HighestModSeq}{(quickResync ? " VANISHED" : string.Empty)})", fetch);
    }

    [Fact]
    public async Task Changed_since_without_a_modseq_baseline_is_refused_before_anything_is_sent()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", 2, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        FolderServerState state = await session.ExamineAsync("INBOX", _cancellationToken);

        Assert.Null(state.HighestModSeq);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.FetchFlagsAsync(new UidRange(1, 2), 5, _cancellationToken));
        Assert.DoesNotContain(proxy.Transcript.ClientCommands(1), c => c.StartsWith("UID FETCH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Full_summaries_carry_envelope_structure_references_unsubscribe_headers_and_server_preview()
    {
        ImapTestAccount account = fixture.CreateAccount();
        TestMessage message = new TestMessageBuilder(7)
            .WithSubject("季度報告")
            .WithFrom("林小美", "mei@example.com")
            .WithTo("Bob", "bob@example.org")
            .WithMessageId("report-7@example.com")
            .WithInReplyTo("plan-6@example.com")
            .WithReferences("root-1@example.com", "plan-6@example.com")
            .WithHtmlBody("<p>內容</p>")
            .WithAttachment("report.bin", 3000)
            .WithFlags(MessageFlags.Seen)
            .Build();
        message.Message.Headers.Add("List-Unsubscribe", "<mailto:leave@example.com?subject=unsubscribe>, <https://lists.example.com/unsubscribe/opaque-token-1234567890>");
        message.Message.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        await account.SeedAsync("INBOX", [message, new TestMessageBuilder(8).Build()], _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);

        FetchResult<FullMessageSummary> result = await session.FetchSummariesAsync(new UidRange(1, 2), _cancellationToken);

        Assert.True(result.IsComplete);
        Assert.Equal(2, result.Items.Count);
        FullMessageSummary summary = result.Items[0];
        Assert.Equal(1u, summary.Uid);
        Assert.Equal(ImapFlagSet.Seen, summary.Flags);
        Assert.NotNull(summary.ModSeq);
        Assert.Equal(message.InternalDate, summary.InternalDate);
        Assert.Equal(MimeBytes.Of(message.Message).Length, summary.Size);
        ImapEnvelope envelope = Assert.IsType<ImapEnvelope>(summary.Envelope);
        Assert.Equal("季度報告", envelope.Subject);
        Assert.Equal([new EnvelopeAddress("林小美", "mei@example.com")], envelope.From);
        Assert.Equal([new EnvelopeAddress("Bob", "bob@example.org")], envelope.To);
        Assert.Equal("report-7@example.com", envelope.MessageId);
        Assert.Equal("plan-6@example.com", envelope.InReplyTo);
        Assert.Equal(["root-1@example.com", "plan-6@example.com"], summary.References);
        Assert.Equal("<mailto:leave@example.com?subject=unsubscribe>, <https://lists.example.com/unsubscribe/opaque-token-1234567890>", summary.ListUnsubscribe);
        Assert.Equal("List-Unsubscribe=One-Click", summary.ListUnsubscribePost);
        Assert.False(string.IsNullOrEmpty(summary.PreviewText));
        Assert.Null(summary.GmailMessageId);
        Assert.Null(summary.Labels);

        // 結構完整保留：mixed(alternative(plain, html), application) 與每個部分的參數、傳輸編碼與大小
        BodyStructurePart body = Assert.IsType<BodyStructurePart>(summary.Body);
        Assert.True(body.IsMultipart);
        Assert.Equal("mixed", body.MediaSubtype, ignoreCase: true);
        Assert.Equal(2, body.Children.Count);
        BodyStructurePart alternative = body.Children[0];
        Assert.Equal("alternative", alternative.MediaSubtype, ignoreCase: true);
        Assert.Equal(["1.1", "1.2"], alternative.Children.Select(p => p.PartSpecifier));
        Assert.Equal("utf-8", alternative.Children[0].Charset, ignoreCase: true);
        Assert.NotNull(alternative.Children[0].Lines);
        BodyStructurePart attachment = body.Children[1];
        Assert.Equal("2", attachment.PartSpecifier);
        Assert.Equal("report.bin", attachment.FileName);
        Assert.Equal("attachment", attachment.Disposition?.Type, ignoreCase: true);
        Assert.Equal("base64", attachment.ContentTransferEncoding, ignoreCase: true);
        Assert.True(attachment.Octets > 3000);

        // 伺服器宣告 PREVIEW 時以 PREVIEW 項目取得，不會另外下載文字部分
        string fetch = Assert.Single(proxy.Transcript.ClientCommands(1), c => c.StartsWith("UID FETCH", StringComparison.Ordinal));
        Assert.Equal(
            "UID FETCH 1:2 (UID FLAGS INTERNALDATE RFC822.SIZE ENVELOPE BODYSTRUCTURE MODSEQ PREVIEW BODY.PEEK[HEADER.FIELDS (LIST-UNSUBSCRIBE LIST-UNSUBSCRIBE-POST REFERENCES)])",
            fetch);
    }

    [Fact]
    public async Task Without_preview_no_preview_text_is_requested_and_no_text_part_is_downloaded()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", 2, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("PREVIEW");
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);

        FetchResult<FullMessageSummary> result = await session.FetchSummariesAsync(new UidRange(1, 2), _cancellationToken);

        Assert.True(result.IsComplete);
        Assert.All(result.Items, s => Assert.Null(s.PreviewText));
        string fetch = Assert.Single(proxy.Transcript.ClientCommands(1), c => c.StartsWith("UID FETCH", StringComparison.Ordinal));
        Assert.DoesNotContain("PREVIEW", fetch, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_set_of_uids_is_fetched_with_compressed_ranges_and_only_requested_uids_are_returned()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", 6, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);

        FetchResult<FullMessageSummary> summaries = await session.FetchSummariesAsync([6, 1, 2, 3, 9], _cancellationToken);
        FetchResult<FlagSummary> flags = await session.FetchFlagsAsync([5, 4], _cancellationToken);

        Assert.Equal([1u, 2u, 3u, 6u], summaries.Items.Select(s => s.Uid));
        Assert.Equal([1u, 2u, 3u, 6u], summaries.ExistingUids.Order());
        Assert.Equal([4u, 5u], flags.Items.Select(s => s.Uid));
        IReadOnlyList<string> fetches = [.. proxy.Transcript.ClientCommands(1).Where(c => c.StartsWith("UID FETCH", StringComparison.Ordinal))];
        Assert.StartsWith("UID FETCH 1:3,6,9 (", fetches[0], StringComparison.Ordinal);
        Assert.StartsWith("UID FETCH 4:5 (", fetches[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_long_uid_set_is_split_into_commands_of_at_most_8000_bytes()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", 1, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);
        uint[] uids = [.. Enumerable.Range(0, 6000).Select(i => (uint)((2 * i) + 1))];

        FetchResult<FlagSummary> result = await session.FetchFlagsAsync(uids, _cancellationToken);

        Assert.True(result.IsComplete);
        Assert.Equal([1u], result.Items.Select(i => i.Uid));
        IReadOnlyList<TranscriptEntry> fetches = [.. proxy.Transcript.Entries.Where(e => e.Kind == TranscriptEntryKind.Command && e.Command!.StartsWith("UID FETCH", StringComparison.Ordinal))];
        Assert.True(fetches.Count > 1);
        Assert.All(fetches, e => Assert.True(e.Text.Length + 2 <= 8000, $"{e.Text.Length} characters"));
        Assert.All(fetches, e => Assert.DoesNotContain("*", e.Text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Existing_uids_and_their_count_come_from_uid_search()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 5, _cancellationToken);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.ExpungeAsync("INBOX", [uids[1]], _cancellationToken);
        }

        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);

        IReadOnlyList<uint> existing = await session.SearchExistingAsync(new UidRange(1, 10), _cancellationToken);
        int count = await session.CountExistingAsync(new UidRange(2, 4), _cancellationToken);

        Assert.Equal([1u, 3u, 4u, 5u], existing);
        Assert.Equal(2, count);
        IReadOnlyList<string> commands = proxy.Transcript.ClientCommands(1);
        Assert.Contains("UID SEARCH RETURN (ALL) UID 1:10", commands);
        Assert.Contains("UID SEARCH RETURN (COUNT) UID 2:4", commands);
    }

    [Fact]
    public async Task Without_esearch_counting_is_refused_and_existing_uids_are_searched_directly()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", 3, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("ESEARCH");
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => session.CountExistingAsync(new UidRange(1, 3), _cancellationToken));
        IReadOnlyList<uint> existing = await session.SearchExistingAsync(new UidRange(1, 3), _cancellationToken);

        Assert.Equal([1u, 2u, 3u], existing);
        Assert.Contains("UID SEARCH UID 1:3", proxy.Transcript.ClientCommands(1));
    }

    [Fact]
    public async Task Unsolicited_expunges_map_to_uids_through_known_sequence_numbers_and_flag_changes_are_recorded()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 5, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("QRESYNC");
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);

        // 只抓取前三封：第五封的序號與 UID 的對應這條連線不知道
        await session.FetchFlagsAsync(new UidRange(1, 3), cancellationToken: _cancellationToken);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AddFlagsAsync("INBOX", [uids[0]], MessageFlags.Flagged, _cancellationToken);
            await seeder.ExpungeAsync("INBOX", [uids[1], uids[4]], _cancellationToken);
        }

        Assert.Empty(session.TakeUnsolicitedChanges());
        await session.ExamineAsync("INBOX", _cancellationToken);
        UnsolicitedChanges changes = Assert.Single(session.TakeUnsolicitedChanges());

        Assert.Equal("INBOX", changes.FolderPath);
        Assert.Equal([uids[1].Id], changes.RemovedUids);
        Assert.Equal(1, changes.UnresolvedExpunges);
        UnsolicitedFlagChange flag = Assert.Single(changes.FlagChanges);
        Assert.Equal(uids[0].Id, flag.Uid);
        Assert.Equal(ImapFlagSet.Flagged, flag.Flags);
        Assert.Equal(3, changes.Count);
        Assert.Empty(session.TakeUnsolicitedChanges());
    }

    [Fact]
    public async Task With_qresync_unsolicited_vanished_reports_uids_directly()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 3, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.ExpungeAsync("INBOX", [uids[2]], _cancellationToken);
        }

        await session.ExamineAsync("INBOX", _cancellationToken);
        UnsolicitedChanges changes = Assert.Single(session.TakeUnsolicitedChanges());

        Assert.Equal([uids[2].Id], changes.RemovedUids);
        Assert.Equal(0, changes.UnresolvedExpunges);
    }

    [Fact]
    public async Task Connection_cut_in_the_middle_of_a_fetch_returns_the_summaries_received_so_far_marked_incomplete()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", 10, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        ProxyRule cut = proxy.AddRule(new ProxyRule("UID FETCH", ProxyAction.CutAfterReplyLines(4)));
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);

        FetchResult<FullMessageSummary> result = await session.FetchSummariesAsync(new UidRange(1, 10), _cancellationToken);
        await cut.Fired;

        Assert.False(result.IsComplete);
        Assert.False(result.MessageLimitReached);
        Assert.Equal(MailErrorReason.ConnectionLost, result.Error?.Reason);
        Assert.Equal([1u, 2u, 3u, 4u], result.Items.Select(i => i.Uid));
        Assert.All(result.Items, i => Assert.NotNull(i.Envelope));
        Assert.Throws<InvalidOperationException>(() => result.ExistingUids);
        Assert.False(session.IsConnected);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ExamineAsync("INBOX", _cancellationToken));
    }

    [Fact]
    public async Task Connection_cut_before_a_command_reaches_the_server_is_connection_lost_and_the_session_is_marked_broken()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.AddRule(new ProxyRule("LIST", ProxyAction.CutBeforeCommand) { Occurrence = 3 });
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);

        MailErrorException error = await Assert.ThrowsAsync<MailErrorException>(() => session.ListFoldersAsync(_cancellationToken));

        Assert.Equal(MailErrorReason.ConnectionLost, error.Error.Reason);
        Assert.Equal(MailErrorCategory.Network, error.Error.Category);
        Assert.False(session.IsConnected);
    }
}
