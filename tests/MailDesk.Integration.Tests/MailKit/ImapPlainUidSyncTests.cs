using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>沒有 CONDSTORE 也沒有 QRESYNC（代理兩者都隱藏）：以 UID 範圍比對同步，以及 UID 範圍「n:*」的陷阱。</summary>
public sealed class ImapPlainUidSyncTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_condstore_highestmodseq_is_zero_and_changed_since_fetch_is_not_supported()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", 2, _cancellationToken);
        await using FaultProxy proxy = StartProxyWithoutModSeq();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);

        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        Assert.Contains("EXAMINE INBOX", proxy.Transcript.ClientCommands());
        Assert.Equal(0UL, client.Inbox.HighestModSeq);
        await Assert.ThrowsAsync<NotSupportedException>(
            () => client.Inbox.FetchAsync(UniqueIdRange.All, 1, MessageSummaryItems.Flags, _cancellationToken));
    }

    [Fact]
    public async Task Plain_sync_finds_deletions_flag_changes_and_new_messages_from_uid_lists()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> known = await account.SeedAsync("INBOX", 5, _cancellationToken);
        FolderState saved = await account.StateAsync("INBOX", _cancellationToken);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.ExpungeAsync("INBOX", [known[1]], _cancellationToken);
            await seeder.AddFlagsAsync("INBOX", [known[2]], MessageFlags.Seen, _cancellationToken);
            await seeder.AppendAsync("INBOX", [new TestMessageBuilder(60).Build()], _cancellationToken);
        }

        await using FaultProxy proxy = StartProxyWithoutModSeq();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        Assert.Equal(saved.UidValidity, client.Inbox.UidValidity);
        IList<UniqueId> present = await client.Inbox.SearchAsync(SearchQuery.Uids([.. known]), _cancellationToken);
        UniqueId[] stillThere = [.. known.Intersect(present)];
        IList<IMessageSummary> flags = await client.Inbox.FetchAsync(stillThere, MessageSummaryItems.UniqueId | MessageSummaryItems.Flags, _cancellationToken);
        IList<IMessageSummary> fresh = await client.Inbox.FetchAsync(
            new UniqueIdRange(new UniqueId(saved.UidNext), UniqueId.MaxValue),
            MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope,
            _cancellationToken);

        Assert.Equal([known[1]], known.Except(present));
        Assert.Equal(MessageFlags.Seen, flags.Single(s => s.UniqueId == known[2]).Flags);
        Assert.Equal(["seed-60@example.com"], fresh.Select(s => s.Envelope?.MessageId));
        Assert.Contains($"UID FETCH {saved.UidNext}:* (UID ENVELOPE)", proxy.Transcript.ClientCommands());
    }

    [Fact]
    public async Task Uid_range_from_uidnext_to_star_returns_the_last_message_when_nothing_is_new()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 3, _cancellationToken);
        using ImapClient client = await account.ConnectAsync(_cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        IList<IMessageSummary> fresh = await client.Inbox.FetchAsync(
            new UniqueIdRange(client.Inbox.UidNext!.Value, UniqueId.MaxValue),
            MessageSummaryItems.UniqueId,
            _cancellationToken);

        // IMAP 的「n:*」中 * 是目前最大的 UID，n 大於它時範圍等於「最大 UID:n」，所以一定至少回傳最後一封；
        // 呼叫端必須過濾掉小於 UIDNEXT 的 UID，否則會把舊郵件當成新郵件
        Assert.Equal([uids[^1]], fresh.Select(s => s.UniqueId));
    }

    private FaultProxy StartProxyWithoutModSeq()
    {
        FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("QRESYNC", "CONDSTORE");
        return proxy;
    }
}
