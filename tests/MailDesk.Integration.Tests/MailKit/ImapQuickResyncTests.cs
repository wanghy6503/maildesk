using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>QRESYNC：啟用方式、以已知狀態開啟資料夾時伺服器回報的刪除與變更、事件的順序與內容，以及狀態過期時的行為。</summary>
public sealed class ImapQuickResyncTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Quick_resync_open_reports_earlier_vanished_uids_then_changed_flags_before_the_open_completes()
    {
        (ImapTestAccount account, IReadOnlyList<UniqueId> uids, FolderState baseline) = await SeedWithBaselineAsync("INBOX", 5);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.ExpungeAsync("INBOX", [uids[1], uids[3]], _cancellationToken);
            await seeder.AddFlagsAsync("INBOX", [uids[0]], MessageFlags.Seen, _cancellationToken);
            await seeder.AppendAsync("INBOX", 1, 50, _cancellationToken);
        }

        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.EnableAsync(ImapFeatures.QuickResync, _cancellationToken);
        var events = new List<string>();
        IMailFolder inbox = client.Inbox;
        inbox.CountChanged += (_, _) => events.Add($"count {inbox.Count}");
        inbox.MessagesVanished += (_, e) => events.Add($"vanished earlier={e.Earlier} {string.Join(',', e.UniqueIds)}");
        inbox.MessageFlagsChanged += (_, e) => events.Add($"flags uid={e.UniqueId} {e.Flags} modseq>{(e.ModSeq > baseline.HighestModSeq ? "baseline" : "none")}");
        inbox.MessageExpunged += (_, e) => events.Add($"expunged {e.Index}");
        inbox.Opened += (_, _) => events.Add("opened");

        await inbox.OpenAsync(FolderAccess.ReadWrite, baseline.UidValidity, baseline.HighestModSeq, [.. uids], _cancellationToken);

        Assert.Contains($"SELECT INBOX (QRESYNC ({baseline.UidValidity} {baseline.HighestModSeq} 1:5))", proxy.Transcript.ClientCommands());

        // 新附加的郵件（UID 6）不在已知的 UID 範圍內，不會出現在回報中，要靠 UIDNEXT 或 EXISTS 發現
        Assert.Equal(["count 4", "vanished earlier=True 2,4", "flags uid=1 Seen modseq>baseline", "opened"], events);
        Assert.Equal(new UniqueId(7), inbox.UidNext);
        Assert.True(inbox.HighestModSeq > baseline.HighestModSeq);
    }

    [Fact]
    public async Task Quick_resync_with_a_stale_uidvalidity_reports_nothing_and_the_caller_must_compare_uidvalidity()
    {
        (ImapTestAccount account, IReadOnlyList<UniqueId> uids, FolderState baseline) = await SeedWithBaselineAsync("Archive", 3);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.ForceUidValidityChangeAsync("Archive", _cancellationToken);
        }

        using ImapClient client = await account.ConnectAsync(_cancellationToken);
        await client.EnableAsync(ImapFeatures.QuickResync, _cancellationToken);
        IMailFolder archive = await client.GetFolderAsync("Archive", _cancellationToken);
        var events = new List<string>();
        archive.MessagesVanished += (_, e) => events.Add("vanished");
        archive.MessageFlagsChanged += (_, e) => events.Add("flags");

        await archive.OpenAsync(FolderAccess.ReadOnly, baseline.UidValidity, baseline.HighestModSeq, [.. uids], _cancellationToken);

        // 伺服器忽略不相符的 QRESYNC 參數，開啟成功但什麼都不回報；只有比較 UIDVALIDITY 才知道整個快取已失效
        Assert.Empty(events);
        Assert.NotEqual(baseline.UidValidity, archive.UidValidity);
        Assert.Equal(3, archive.Count);
    }

    [Fact]
    public async Task Quick_resync_without_known_uids_reports_every_uid_expunged_since_the_modseq()
    {
        (ImapTestAccount account, IReadOnlyList<UniqueId> uids, FolderState baseline) = await SeedWithBaselineAsync("INBOX", 5);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.ExpungeAsync("INBOX", [uids[1]], _cancellationToken);
            await seeder.ExpungeAsync("INBOX", [uids[2]], _cancellationToken);
        }

        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.EnableAsync(ImapFeatures.QuickResync, _cancellationToken);
        var vanished = new List<UniqueId>();
        client.Inbox.MessagesVanished += (_, e) => vanished.AddRange(e.UniqueIds);

        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, baseline.UidValidity, baseline.HighestModSeq, [], _cancellationToken);

        Assert.Contains($"EXAMINE INBOX (QRESYNC ({baseline.UidValidity} {baseline.HighestModSeq}))", proxy.Transcript.ClientCommands());
        Assert.Equal([uids[1], uids[2]], vanished);
    }

    [Fact]
    public async Task Once_qresync_is_enabled_expunges_while_selected_arrive_as_vanished_with_uids()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 3, _cancellationToken);
        using ImapClient client = await account.ConnectAsync(_cancellationToken);
        await client.EnableAsync(ImapFeatures.QuickResync, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        var events = new List<string>();
        client.Inbox.MessagesVanished += (_, e) => events.Add($"vanished earlier={e.Earlier} {string.Join(',', e.UniqueIds)}");
        client.Inbox.MessageExpunged += (_, e) => events.Add($"expunged {e.Index}");
        client.Inbox.CountChanged += (_, _) => events.Add($"count {client.Inbox.Count}");
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.ExpungeAsync("INBOX", [uids[1]], _cancellationToken);
        }

        await client.NoOpAsync(_cancellationToken);

        Assert.Equal(["vanished earlier=False 2", "count 2"], events);
    }

    [Fact]
    public async Task Uid_fetch_changed_since_adds_the_vanished_modifier_and_reports_deletions_only_through_the_event()
    {
        (ImapTestAccount account, IReadOnlyList<UniqueId> uids, FolderState baseline) = await SeedWithBaselineAsync("INBOX", 4);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.ExpungeAsync("INBOX", [uids[0]], _cancellationToken);
            await seeder.AddFlagsAsync("INBOX", [uids[2]], MessageFlags.Flagged, _cancellationToken);
        }

        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.EnableAsync(ImapFeatures.QuickResync, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        var vanished = new List<(bool Earlier, UniqueId Uid)>();
        client.Inbox.MessagesVanished += (_, e) => vanished.AddRange(e.UniqueIds.Select(u => (e.Earlier, u)));

        IList<IMessageSummary> changed = await client.Inbox.FetchAsync(
            UniqueIdRange.All,
            baseline.HighestModSeq,
            MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.ModSeq,
            _cancellationToken);

        Assert.Contains(
            $"UID FETCH 1:* (UID FLAGS MODSEQ) (CHANGEDSINCE {baseline.HighestModSeq} VANISHED)",
            proxy.Transcript.ClientCommands());

        // 回傳值只有變更過的郵件；刪除在同一個命令中以 VANISHED (EARLIER) 回報，只能從事件取得
        Assert.Equal([uids[2]], changed.Select(s => s.UniqueId));
        Assert.Equal([(true, uids[0])], vanished);
    }

    [Fact]
    public async Task Quick_resync_open_without_enable_throws_invalid_operation()
    {
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(_cancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.Inbox.OpenAsync(FolderAccess.ReadOnly, 1, 1, [], _cancellationToken));
        Assert.True(client.IsConnected);
    }

    /// <summary>附加郵件並做一次 STORE 讓 Dovecot 啟用 mod-sequence，再取得同步基準（UIDVALIDITY 與 HIGHESTMODSEQ）。</summary>
    private async Task<(ImapTestAccount Account, IReadOnlyList<UniqueId> Uids, FolderState Baseline)> SeedWithBaselineAsync(string folder, int count)
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync(folder, count, _cancellationToken);
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken);
        await seeder.AddFlagsAsync(folder, [uids[^1]], MessageFlags.Answered, _cancellationToken);
        FolderState baseline = await seeder.GetFolderStateAsync(folder, _cancellationToken);
        Assert.True(baseline.HighestModSeq > 0);
        return (account, uids, baseline);
    }
}
