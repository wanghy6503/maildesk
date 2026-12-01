using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>搬移與複製：MOVE 與退回路徑實際送出的命令、COPYUID 對照、隱藏 UIDPLUS 時的行為，以及回覆遺失後如何查明結果。</summary>
public sealed class ImapMoveCopyTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Move_with_the_move_extension_is_one_uid_move_and_returns_the_copyuid_mapping()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("Archive", 2, _cancellationToken);
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 3, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        IMailFolder archive = await client.GetFolderAsync("Archive", _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);

        UniqueIdMap map = await client.Inbox.MoveToAsync([.. uids], archive, _cancellationToken);

        Assert.Equal(["UID MOVE 1:3 Archive"], proxy.Transcript.ClientCommands().Where(c => c.Contains("Archive", StringComparison.Ordinal)));
        Assert.Equal(uids, map.Source);
        Assert.Equal([new UniqueId(3), new UniqueId(4), new UniqueId(5)], map.Destination);
        Assert.Equal(new UniqueId(4), map[uids[1]]);
        Assert.Equal(0, client.Inbox.Count);
    }

    [Fact]
    public async Task Move_without_the_move_extension_uses_copy_store_and_uid_expunge_and_never_a_bare_expunge()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 3, _cancellationToken);
        await using (ImapSeeder other = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await other.AddFlagsAsync("INBOX", [uids[2]], MessageFlags.Deleted, _cancellationToken);
        }

        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("MOVE");
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        IMailFolder archive = await client.GetFolderAsync("Archive", _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);

        UniqueIdMap map = await client.Inbox.MoveToAsync([uids[0]], archive, _cancellationToken);

        Assert.Equal(
            ["UID COPY 1 Archive", "UID STORE 1 +FLAGS.SILENT (\\Deleted)", "UID EXPUNGE 1"],
            proxy.Transcript.ClientCommands().SkipWhile(c => !c.StartsWith("SELECT", StringComparison.Ordinal)).Skip(1));
        Assert.Equal([new UniqueId(1)], map.Destination);

        // 另一個用戶端標記刪除的第三封沒有受到影響
        FolderState inbox = await account.StateAsync("INBOX", _cancellationToken);
        Assert.Equal([(uids[1], MessageFlags.None), (uids[2], MessageFlags.Deleted)], inbox.Messages.Select(m => (m.Uid, m.Flags)));
    }

    [Fact]
    public async Task Move_without_move_and_uidplus_sends_a_bare_expunge_and_briefly_undeletes_messages_another_client_deleted()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 3, _cancellationToken);
        await using (ImapSeeder other = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await other.AddFlagsAsync("INBOX", [uids[2]], MessageFlags.Deleted, _cancellationToken);
        }

        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("MOVE", "UIDPLUS");
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        IMailFolder archive = await client.GetFolderAsync("Archive", _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);

        UniqueIdMap map = await client.Inbox.MoveToAsync([uids[0]], archive, _cancellationToken);

        // MailKit 先把 UID 換成序號再 COPY，接著找出其他已標記刪除的郵件、暫時取消它們的 \Deleted，
        // 送出一般 EXPUNGE，再把 \Deleted 加回去。伺服器雖然仍回傳 COPYUID，沒有宣告 UIDPLUS 時對照一律是空的
        Assert.Equal(
            [
                "SEARCH UID 1",
                "COPY 1 Archive",
                "UID STORE 1 +FLAGS.SILENT (\\Deleted)",
                "UID SEARCH RETURN (ALL) DELETED NOT UID 1",
                "UID STORE 3 -FLAGS.SILENT (\\Deleted)",
                "EXPUNGE",
                "UID STORE 3 +FLAGS.SILENT (\\Deleted)",
            ],
            proxy.Transcript.ClientCommands().SkipWhile(c => !c.StartsWith("SELECT", StringComparison.Ordinal)).Skip(1));
        Assert.Contains(proxy.Transcript.Entries, e => e.Text.Contains("[COPYUID ", StringComparison.Ordinal));
        Assert.Empty(map);
        FolderState inbox = await account.StateAsync("INBOX", _cancellationToken);
        Assert.Equal([(uids[1], MessageFlags.None), (uids[2], MessageFlags.Deleted)], inbox.Messages.Select(m => (m.Uid, m.Flags)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recommended_fallback_move_never_sends_a_bare_expunge(bool uidPlus)
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 2, _cancellationToken);
        await using (ImapSeeder other = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await other.AddFlagsAsync("INBOX", [uids[1]], MessageFlags.Deleted, _cancellationToken);
        }

        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities(uidPlus ? ["MOVE"] : ["MOVE", "UIDPLUS"]);
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        IMailFolder source = client.Inbox;
        IMailFolder destination = await client.GetFolderAsync("Archive", _cancellationToken);
        await source.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        IList<UniqueId> moving = [uids[0]];

        UniqueIdMap map;
        if (client.Capabilities.Contains(ImapCapability.Move))
        {
            map = await source.MoveToAsync(moving, destination, _cancellationToken);
        }
        else
        {
            map = await source.CopyToAsync(moving, destination, _cancellationToken);
            await source.AddFlagsAsync(moving, MessageFlags.Deleted, true, _cancellationToken);
            if (client.Capabilities.Contains(ImapCapability.UidPlus))
            {
                await source.ExpungeAsync(moving, _cancellationToken);
            }
        }

        Assert.DoesNotContain("EXPUNGE", proxy.Transcript.ClientCommands());
        Assert.Equal(uidPlus ? 1 : 0, map.Count);
        Assert.Equal(["seed-1@example.com"], (await account.StateAsync("Archive", _cancellationToken)).MessageIds());

        // 沒有 UIDPLUS 時停在「已複製、已標記刪除」，等使用者明確清空資料夾；別人標記刪除的郵件在兩種情況都不受影響
        FolderState inbox = await account.StateAsync("INBOX", _cancellationToken);
        (UniqueId, MessageFlags)[] expected = uidPlus
            ? [(uids[1], MessageFlags.Deleted)]
            : [(uids[0], MessageFlags.Deleted), (uids[1], MessageFlags.Deleted)];
        Assert.Equal(expected, inbox.Messages.Select(m => (m.Uid, m.Flags)));
    }

    [Fact]
    public async Task Copy_returns_the_uid_map_only_when_uidplus_is_advertised()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 2, _cancellationToken);
        await using FaultProxy withUidPlus = fixture.StartProxy();
        await using FaultProxy withoutUidPlus = fixture.StartProxy();
        withoutUidPlus.HideCapabilities("UIDPLUS");

        UniqueIdMap mapped = await CopyAsync(account, withUidPlus, uids[0]);
        UniqueIdMap unmapped = await CopyAsync(account, withoutUidPlus, uids[1]);

        Assert.Equal([new UniqueId(1)], mapped.Destination);
        Assert.Contains("UID COPY 1 Archive", withUidPlus.Transcript.ClientCommands());
        Assert.Empty(unmapped);
        Assert.Contains("COPY 2 Archive", withoutUidPlus.Transcript.ClientCommands());
        FolderState archive = await account.StateAsync("Archive", _cancellationToken);
        Assert.Equal(["seed-1@example.com", "seed-2@example.com"], archive.MessageIds());
    }

    [Fact]
    public async Task Move_request_callbacks_report_exactly_what_the_server_moved()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 3, _cancellationToken);
        using ImapClient client = await account.ConnectAsync(_cancellationToken);
        IMailFolder archive = await client.GetFolderAsync("Archive", _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        var request = new RecordingMoveRequest(archive);

        await client.Inbox.MoveToAsync([.. uids], request, _cancellationToken);

        Assert.Equal(["started 1,2,3", "completed 1,2,3 -> 1,2,3"], request.Log);
    }

    [Fact]
    public async Task Lost_move_reply_is_resolved_by_looking_for_the_uid_in_the_source_and_the_message_id_in_the_destination()
    {
        ImapTestAccount account = fixture.CreateAccount();
        TestMessage message = new TestMessageBuilder(70).WithMessageId("move-70@example.com").Build();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", [message], _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.AddRule(new ProxyRule("UID MOVE", ProxyAction.CutBeforeReply));
        using (ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken))
        {
            IMailFolder archive = await client.GetFolderAsync("Archive", _cancellationToken);
            await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
            ImapProtocolException lost = await Assert.ThrowsAsync<ImapProtocolException>(() => client.Inbox.MoveToAsync([uids[0]], archive, _cancellationToken));
            Assert.Equal(ProtocolErrorType.UnexpectedDisconnect, lost.ErrorType);
        }

        // 重新連線查明：來源還有沒有這個 UID（UIDVALIDITY 不變時 UID 不會重複使用），目的地有沒有這個 Message-ID
        using ImapClient check = await account.ConnectAsync(_cancellationToken);
        await check.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        IList<UniqueId> stillInSource = await check.Inbox.SearchAsync(SearchQuery.Uids([uids[0]]), _cancellationToken);
        IMailFolder destination = await check.GetFolderAsync("Archive", _cancellationToken);
        await destination.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        IList<UniqueId> candidates = await destination.SearchAsync(SearchQuery.HeaderContains("Message-ID", "move-70@example.com"), _cancellationToken);
        IList<IMessageSummary> verified = await destination.FetchAsync(candidates, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope, _cancellationToken);

        Assert.Empty(stillInSource);
        Assert.Equal(["move-70@example.com"], verified.Select(s => s.Envelope?.MessageId));
    }

    private async Task<UniqueIdMap> CopyAsync(ImapTestAccount account, FaultProxy proxy, UniqueId uid)
    {
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        IMailFolder archive = await client.GetFolderAsync("Archive", _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        return await client.Inbox.CopyToAsync([uid], archive, _cancellationToken);
    }

    private sealed class RecordingMoveRequest(IMailFolder destination) : MoveRequest(destination)
    {
        public List<string> Log { get; } = [];

        public override void OnStarted(IMailFolder folder, IList<UniqueId> uids) => Log.Add($"started {string.Join(',', uids)}");

        public override void OnCompleted(IMailFolder folder, UniqueIdMap map) =>
            Log.Add($"completed {string.Join(',', map.Source)} -> {string.Join(',', map.Destination)}");
    }
}
