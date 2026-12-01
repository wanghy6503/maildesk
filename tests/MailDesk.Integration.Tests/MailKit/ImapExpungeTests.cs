using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>只清除指定的 UID：有 UIDPLUS 時安全；沒有 UIDPLUS 時 MailKit 改用一般 EXPUNGE，會清掉競爭中被其他用戶端標記刪除的郵件。</summary>
public sealed class ImapExpungeTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Expunging_specific_uids_uses_uid_expunge_and_spares_messages_another_client_marked_deleted()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 3, _cancellationToken);
        await using (ImapSeeder other = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await other.AddFlagsAsync("INBOX", [uids[2]], MessageFlags.Deleted, _cancellationToken);
        }

        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);

        await client.Inbox.AddFlagsAsync(uids[0], MessageFlags.Deleted, true, _cancellationToken);
        await client.Inbox.ExpungeAsync([uids[0]], _cancellationToken);

        Assert.Contains("UID EXPUNGE 1", proxy.Transcript.ClientCommands());
        Assert.DoesNotContain("EXPUNGE", proxy.Transcript.ClientCommands());
        FolderState inbox = await account.StateAsync("INBOX", _cancellationToken);
        Assert.Equal([(uids[1], MessageFlags.None), (uids[2], MessageFlags.Deleted)], inbox.Messages.Select(m => (m.Uid, m.Flags)));
    }

    [Fact]
    public async Task Without_uidplus_expunging_specific_uids_falls_back_to_a_bare_expunge_that_can_destroy_a_concurrent_deletion()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 3, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("UIDPLUS");
        ProxyRule window = proxy.AddRule(new ProxyRule("EXPUNGE", ProxyAction.DelayCommand(TimeSpan.FromMilliseconds(500))));
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        await client.Inbox.AddFlagsAsync(uids[0], MessageFlags.Deleted, true, _cancellationToken);

        Task expunge = client.Inbox.ExpungeAsync([uids[0]], _cancellationToken);

        // 一般 EXPUNGE 送出之前，另一個用戶端把第二封標記為刪除（例如使用者在另一台裝置按了刪除、打算稍後復原）
        await window.Fired.WaitAsync(_cancellationToken);
        await using (ImapSeeder other = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await other.AddFlagsAsync("INBOX", [uids[1]], MessageFlags.Deleted, _cancellationToken);
        }

        await expunge;

        Assert.Contains("EXPUNGE", proxy.Transcript.ClientCommands());
        Assert.DoesNotContain(proxy.Transcript.ClientCommands(), c => c.StartsWith("UID EXPUNGE", StringComparison.Ordinal));
        FolderState inbox = await account.StateAsync("INBOX", _cancellationToken);
        Assert.Equal([uids[2]], inbox.Messages.Select(m => m.Uid));
    }

    [Fact]
    public async Task Expunge_without_uids_removes_every_message_marked_deleted_by_anyone()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 3, _cancellationToken);
        await using (ImapSeeder other = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await other.AddFlagsAsync("INBOX", [uids[2]], MessageFlags.Deleted, _cancellationToken);
        }

        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        await client.Inbox.AddFlagsAsync(uids[0], MessageFlags.Deleted, true, _cancellationToken);

        await client.Inbox.ExpungeAsync(_cancellationToken);

        Assert.Contains("EXPUNGE", proxy.Transcript.ClientCommands());
        Assert.Equal([uids[1]], (await account.StateAsync("INBOX", _cancellationToken)).Messages.Select(m => m.Uid));
    }
}
