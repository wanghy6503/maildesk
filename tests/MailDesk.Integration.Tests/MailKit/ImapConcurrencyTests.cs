using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>ImapClient 的並行規則：一條連線同一時間只能有一個命令，非同步呼叫不會排隊，事件在命令進行中觸發。</summary>
public sealed class ImapConcurrencyTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Overlapping_async_commands_on_one_client_throw_instead_of_queueing()
    {
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.AddRule(new ProxyRule("NOOP", ProxyAction.DelayReply(TimeSpan.FromMilliseconds(300))));
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);

        Task first = client.NoOpAsync(_cancellationToken);
        InvalidOperationException second = await Assert.ThrowsAsync<InvalidOperationException>(() => client.NoOpAsync(_cancellationToken));
        await first;

        Assert.Equal(
            "The ImapClient is currently busy processing a command in another thread. Lock the SyncRoot property to properly synchronize your threads.",
            second.Message);

        // 第二個呼叫在用戶端就被拒絕，沒有送到伺服器，也不影響第一個命令與連線
        Assert.Single(proxy.Transcript.ClientCommands(), "NOOP");
        Assert.True(client.IsConnected);
        await client.NoOpAsync(_cancellationToken);
    }

    [Fact]
    public async Task Folder_events_fire_inside_the_running_command_and_a_command_issued_from_a_handler_is_rejected()
    {
        ImapTestAccount account = fixture.CreateAccount();
        using ImapClient client = await account.ConnectAsync(_cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        await account.SeedAsync("INBOX", 1, _cancellationToken);
        bool noopReturned = false;
        bool? handlerRanBeforeReturn = null;
        Task? commandFromHandler = null;
        Exception? thrownInHandler = null;
        client.Inbox.CountChanged += (_, _) =>
        {
            handlerRanBeforeReturn = !noopReturned;
            try
            {
                commandFromHandler = client.Inbox.FetchAsync(0, -1, MessageSummaryItems.UniqueId, _cancellationToken);
            }
            catch (InvalidOperationException ex)
            {
                thrownInHandler = ex;
            }
        };

        await client.NoOpAsync(_cancellationToken);
        noopReturned = true;

        Assert.True(handlerRanBeforeReturn);
        Assert.Null(thrownInHandler);
        Assert.NotNull(commandFromHandler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => commandFromHandler);
        Assert.Equal(1, client.Inbox.Count);
    }

    [Fact]
    public async Task Two_clients_for_the_same_account_run_commands_concurrently()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.AddRule(new ProxyRule("NOOP", ProxyAction.DelayReply(TimeSpan.FromSeconds(2))) { ConnectionId = 1 });
        using ImapClient slow = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        using ImapClient fast = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);

        Task delayed = slow.NoOpAsync(_cancellationToken);
        UniqueId? appended = await fast.Inbox.AppendAsync(new TestMessageBuilder(1).Build().ToAppendRequest(), _cancellationToken);

        // 每個 ImapClient 有自己的連線與鎖；同一個帳號的命令連線與 IDLE 連線因此彼此獨立
        Assert.False(delayed.IsCompleted);
        Assert.NotNull(appended);
        await delayed;
    }
}
