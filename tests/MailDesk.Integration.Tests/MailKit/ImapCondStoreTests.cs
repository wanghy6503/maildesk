using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>只有 CONDSTORE（代理隱藏 QRESYNC）：以 mod-sequence 取得變更，刪除則必須另外核對。</summary>
public sealed class ImapCondStoreTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Changed_since_fetch_returns_only_changed_messages_and_says_nothing_about_deletions()
    {
        (ImapTestAccount account, IReadOnlyList<UniqueId> uids, FolderState baseline) = await SeedWithBaselineAsync(4);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AddFlagsAsync("INBOX", [uids[0]], MessageFlags.Flagged, _cancellationToken);
            await seeder.ExpungeAsync("INBOX", [uids[1]], _cancellationToken);
        }

        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("QRESYNC");
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await Assert.ThrowsAsync<NotSupportedException>(() => client.EnableAsync(ImapFeatures.QuickResync, _cancellationToken));
        var vanished = new List<UniqueId>();
        client.Inbox.MessagesVanished += (_, e) => vanished.AddRange(e.UniqueIds);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        IList<IMessageSummary> changed = await client.Inbox.FetchAsync(
            UniqueIdRange.All,
            baseline.HighestModSeq,
            MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.ModSeq,
            _cancellationToken);

        Assert.Contains($"UID FETCH 1:* (UID FLAGS MODSEQ) (CHANGEDSINCE {baseline.HighestModSeq})", proxy.Transcript.ClientCommands());
        Assert.Equal([uids[0]], changed.Select(s => s.UniqueId));
        Assert.True(changed[0].ModSeq > baseline.HighestModSeq);
        Assert.Empty(vanished);
    }

    [Fact]
    public async Task Deletions_are_found_by_comparing_uid_search_all_with_the_known_uids()
    {
        (ImapTestAccount account, IReadOnlyList<UniqueId> uids, _) = await SeedWithBaselineAsync(4);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.ExpungeAsync("INBOX", [uids[1], uids[2]], _cancellationToken);
        }

        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("QRESYNC");
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        // 只問已知範圍內還存在的 UID，回應大小與已知郵件數成正比，不必列出整個資料夾
        IList<UniqueId> present = await client.Inbox.SearchAsync(SearchQuery.Uids([.. uids]), _cancellationToken);

        Assert.Contains("UID SEARCH RETURN (ALL) UID 1:4", proxy.Transcript.ClientCommands());
        Assert.Equal([uids[1], uids[2]], uids.Except(present));
    }

    [Fact]
    public async Task Expunge_while_selected_without_qresync_reports_an_index_and_no_uid()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 3, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("QRESYNC");
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        var expunged = new List<int>();
        var vanished = new List<UniqueId>();
        client.Inbox.MessageExpunged += (_, e) => expunged.Add(e.Index);
        client.Inbox.MessagesVanished += (_, e) => vanished.AddRange(e.UniqueIds);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.ExpungeAsync("INBOX", [uids[1]], _cancellationToken);
        }

        await client.NoOpAsync(_cancellationToken);

        // 事件只帶序號（從 0 起算），呼叫端必須自己維護序號與 UID 的對照才能知道是哪一封
        Assert.Equal([1], expunged);
        Assert.Empty(vanished);
        Assert.Equal(2, client.Inbox.Count);
    }

    private async Task<(ImapTestAccount Account, IReadOnlyList<UniqueId> Uids, FolderState Baseline)> SeedWithBaselineAsync(int count)
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", count, _cancellationToken);
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken);
        await seeder.AddFlagsAsync("INBOX", [uids[^1]], MessageFlags.Answered, _cancellationToken);
        return (account, uids, await seeder.GetFolderStateAsync("INBOX", _cancellationToken));
    }
}
