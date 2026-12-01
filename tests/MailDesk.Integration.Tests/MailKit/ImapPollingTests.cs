using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>不使用 IDLE 時取得變更：NOOP 帶回待處理的通知，STATUS 查詢未選取資料夾的計數。</summary>
public sealed class ImapPollingTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Noop_delivers_pending_changes_of_the_selected_folder_through_folder_events()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 2, _cancellationToken);
        using ImapClient client = await account.ConnectAsync(_cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        var events = new List<string>();
        client.Inbox.CountChanged += (_, _) => events.Add($"count {client.Inbox.Count}");
        client.Inbox.MessageFlagsChanged += (_, e) => events.Add($"flags {e.Index} {e.Flags}");
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", 1, 40, _cancellationToken);
            await seeder.AddFlagsAsync("INBOX", [uids[0]], MessageFlags.Flagged, _cancellationToken);
        }

        Assert.Empty(events);
        await client.NoOpAsync(_cancellationToken);

        Assert.Equal(["flags 0 Flagged, Recent", "count 3"], events);
    }

    [Fact]
    public async Task Status_reports_counts_and_modseq_of_a_folder_that_is_not_selected()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("Archive", 3, _cancellationToken);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AddFlagsAsync("Archive", [uids[0]], MessageFlags.Seen, _cancellationToken);
        }

        FolderState server = await account.StateAsync("Archive", _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        IMailFolder archive = await client.GetFolderAsync("Archive", _cancellationToken);

        await archive.StatusAsync(
            StatusItems.Count | StatusItems.Unread | StatusItems.UidNext | StatusItems.UidValidity | StatusItems.HighestModSeq | StatusItems.Size,
            _cancellationToken);

        Assert.Contains("STATUS Archive (MESSAGES UIDNEXT UIDVALIDITY UNSEEN HIGHESTMODSEQ SIZE)", proxy.Transcript.ClientCommands());
        Assert.Equal((3, 2), (archive.Count, archive.Unread));
        Assert.Equal(new UniqueId(4), archive.UidNext);
        Assert.Equal(server.UidValidity, archive.UidValidity);
        Assert.Equal(server.HighestModSeq, archive.HighestModSeq);
        long? size = archive.Size;
        Assert.True(size > 0);
        Assert.True(client.Inbox.IsOpen);
        Assert.False(archive.IsOpen);
    }
}
