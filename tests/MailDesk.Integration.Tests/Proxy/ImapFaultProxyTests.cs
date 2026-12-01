using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using MimeKit;

namespace MailDesk.Integration.Tests.Proxy;

public sealed class ImapFaultProxyTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Message_appended_through_the_proxy_is_fetched_back_unchanged(bool synchronizingLiteral)
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = StartProxy();
        if (synchronizingLiteral)
        {
            // 沒有 LITERAL+ 時，用戶端必須等伺服器回覆「+」才送出 literal 內容
            proxy.HideCapabilities("LITERAL+");
        }

        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        TestMessage message = new TestMessageBuilder(7).WithHtmlBody("<p>Hello</p>").WithAttachment("notes.bin", 2048).Build();

        UniqueId? uid = await client.Inbox.AppendAsync(message.ToAppendRequest(), _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        MimeMessage fetched = await client.Inbox.GetMessageAsync(uid!.Value, _cancellationToken);
        await client.DisconnectAsync(true, _cancellationToken);

        Assert.Equal(MimeBytes.Of(message.Message), MimeBytes.Of(fetched));
        TranscriptEntry[] entries = [.. proxy.Transcript.Entries];
        int append = Array.FindIndex(entries, e => e.Command?.StartsWith("APPEND INBOX", StringComparison.Ordinal) == true);
        TranscriptEntry next = entries[append + 1];
        Assert.Equal(synchronizingLiteral, next.Direction == TranscriptDirection.ServerToClient && next.Text.StartsWith('+'));
        Assert.Equal(TranscriptEntryKind.Literal, entries[append + (synchronizingLiteral ? 2 : 1)].Kind);
    }

    [Fact]
    public async Task Server_refusing_a_synchronizing_literal_does_not_desynchronize_the_proxy()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.CreateFolderAsync("Doomed", _cancellationToken);
        }

        await using FaultProxy proxy = StartProxy();
        proxy.HideCapabilities("LITERAL+");
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        client.Timeout = 5000;
        IMailFolder doomed = await client.GetFolderAsync("Doomed", _cancellationToken);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.DeleteFolderAsync("Doomed", _cancellationToken);
        }

        // 伺服器以 tagged NO 拒絕而不送「+」，用戶端不會送出 literal；代理若仍等著讀 literal，下一個命令就會被吞掉
        await Assert.ThrowsAsync<FolderNotFoundException>(() => doomed.AppendAsync(new TestMessageBuilder(13).Build().ToAppendRequest(), _cancellationToken));
        await client.NoOpAsync(_cancellationToken);
        UniqueId? uid = await client.Inbox.AppendAsync(new TestMessageBuilder(14).Build().ToAppendRequest(), _cancellationToken);

        Assert.NotNull(uid);
        Assert.Single(proxy.Transcript.Entries, e => e.Kind == TranscriptEntryKind.Literal && e.Direction == TranscriptDirection.ClientToServer);
        Assert.Contains("NOOP", proxy.Transcript.ClientCommands());
    }

    [Fact]
    public async Task Cut_closes_both_the_client_side_and_the_server_side()
    {
        using var upstream = new TcpListener(IPAddress.Loopback, 0);
        upstream.Start();
        await using FaultProxy proxy = FaultProxy.Start("127.0.0.1", ((IPEndPoint)upstream.LocalEndpoint).Port, ProxyProtocol.Imap);
        ProxyRule rule = proxy.AddRule(new ProxyRule(command => command == "NOOP", ProxyAction.CutBeforeCommand));
        using var client = new TcpClient();
        await client.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        using Socket server = await upstream.AcceptSocketAsync(_cancellationToken);
        using var clientReader = new StreamReader(client.GetStream());

        await server.SendAsync("* OK ready\r\n"u8.ToArray(), _cancellationToken);
        Assert.Equal("* OK ready", await clientReader.ReadLineAsync(_cancellationToken));
        await client.GetStream().WriteAsync("a1 NOOP\r\n"u8.ToArray(), _cancellationToken);
        await rule.Fired;

        // 用戶端看到連線被關閉；伺服器端也被關閉，而且從未收到那個命令
        Assert.Null(await clientReader.ReadLineAsync(_cancellationToken));
        Assert.Equal(0, await server.ReceiveAsync(new byte[64], _cancellationToken));
    }

    [Fact]
    public async Task Cut_before_uid_move_leaves_the_message_where_it_was()
    {
        (ImapTestAccount account, UniqueId uid, string messageId) = await SeedOneMessageAsync();
        await using FaultProxy proxy = StartProxy();
        ProxyRule rule = proxy.AddRule(new ProxyRule("UID MOVE", ProxyAction.CutBeforeCommand));
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        IMailFolder archive = await client.GetFolderAsync("Archive", _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);

        await AssertConnectionLostAsync(client, () => client.Inbox.MoveToAsync(uid, archive, _cancellationToken));
        await rule.Fired;

        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken);
        Assert.Equal([messageId], MessageIds(await seeder.GetFolderStateAsync("INBOX", _cancellationToken)));
        Assert.Empty(MessageIds(await seeder.GetFolderStateAsync("Archive", _cancellationToken)));
    }

    [Fact]
    public async Task Lost_reply_to_uid_move_hides_a_move_the_server_completed()
    {
        (ImapTestAccount account, UniqueId uid, string messageId) = await SeedOneMessageAsync();
        await using FaultProxy proxy = StartProxy();
        ProxyRule rule = proxy.AddRule(new ProxyRule("UID MOVE", ProxyAction.CutBeforeReply));
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        IMailFolder archive = await client.GetFolderAsync("Archive", _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);

        await AssertConnectionLostAsync(client, () => client.Inbox.MoveToAsync(uid, archive, _cancellationToken));
        await rule.Fired;

        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken);
        Assert.Empty(MessageIds(await seeder.GetFolderStateAsync("INBOX", _cancellationToken)));
        Assert.Equal([messageId], MessageIds(await seeder.GetFolderStateAsync("Archive", _cancellationToken)));
    }

    [Fact]
    public async Task Lost_reply_to_the_second_append_hides_a_message_the_server_stored()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = StartProxy();
        ProxyRule rule = proxy.AddRule(new ProxyRule("APPEND", ProxyAction.CutBeforeReply) { Occurrence = 2 });
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        TestMessage first = new TestMessageBuilder(1).Build();
        TestMessage second = new TestMessageBuilder(2).Build();

        await client.Inbox.AppendAsync(first.ToAppendRequest(), _cancellationToken);
        await AssertConnectionLostAsync(client, () => client.Inbox.AppendAsync(second.ToAppendRequest(), _cancellationToken));
        await rule.Fired;

        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken);
        Assert.Equal([first.MessageId, second.MessageId], MessageIds(await seeder.GetFolderStateAsync("INBOX", _cancellationToken)));
    }

    [Fact]
    public async Task Cut_after_reply_lines_relays_only_the_first_part_of_the_reply()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids;
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            uids = await seeder.AppendAsync("INBOX", 3, 1, _cancellationToken);
        }

        await using FaultProxy proxy = StartProxy();
        ProxyRule rule = proxy.AddRule(new ProxyRule("UID FETCH", ProxyAction.CutAfterReplyLines(1)));
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        await AssertConnectionLostAsync(client, () => client.Inbox.FetchAsync([.. uids], MessageSummaryItems.Envelope, _cancellationToken));
        await rule.Fired;

        TranscriptEntry[] entries = [.. proxy.Transcript.Entries];
        int fetch = Array.FindIndex(entries, e => e.Command?.StartsWith("UID FETCH", StringComparison.Ordinal) == true);
        TranscriptEntry relayed = Assert.Single(entries.Skip(fetch + 1), e => e.Direction == TranscriptDirection.ServerToClient);
        Assert.Matches(@"^\* \d+ FETCH ", relayed.Text);
    }

    [Fact]
    public async Task Stall_after_reply_lines_relays_the_first_part_of_the_reply_then_withholds_the_rest()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids;
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            uids = await seeder.AppendAsync("INBOX", 3, 1, _cancellationToken);
        }

        await using FaultProxy proxy = StartProxy();
        ProxyRule rule = proxy.AddRule(new ProxyRule("UID FETCH", ProxyAction.StallAfterReplyLines(1)));
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        client.Timeout = 1000;

        Exception? exception = await Record.ExceptionAsync(() => client.Inbox.FetchAsync([.. uids], MessageSummaryItems.Flags, _cancellationToken));
        await rule.Fired;

        // 用戶端只收到第一行 FETCH，其餘的回覆被扣住，最後因逾時放棄；之後送出的資料也不再轉送給伺服器
        Assert.IsType<TimeoutException>(exception);
        TranscriptEntry[] entries = [.. proxy.Transcript.Entries];
        int fetch = Array.FindIndex(entries, e => e.Command?.StartsWith("UID FETCH", StringComparison.Ordinal) == true);
        TranscriptEntry relayed = Assert.Single(entries.Skip(fetch + 1), e => e.Direction == TranscriptDirection.ServerToClient);
        Assert.Matches(@"^\* \d+ FETCH ", relayed.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delayed_command_or_reply_holds_the_client_for_at_least_the_delay(bool delayCommand)
    {
        TimeSpan delay = TimeSpan.FromMilliseconds(400);
        await using FaultProxy proxy = StartProxy();
        ProxyRule rule = proxy.AddRule(new ProxyRule("NOOP", delayCommand ? ProxyAction.DelayCommand(delay) : ProxyAction.DelayReply(delay)));
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);

        var stopwatch = Stopwatch.StartNew();
        await client.NoOpAsync(_cancellationToken);
        stopwatch.Stop();

        Assert.Equal(1, rule.FireCount);
        Assert.True(stopwatch.Elapsed >= delay - TimerTolerance, $"NOOP finished after {stopwatch.Elapsed}, before the {delay} delay.");
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task Client_can_cancel_a_command_whose_reply_is_delayed()
    {
        await using FaultProxy proxy = StartProxy();
        ProxyRule rule = proxy.AddRule(new ProxyRule("NOOP", ProxyAction.DelayReply(TimeSpan.FromMinutes(5))));
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);

        Task noop = client.NoOpAsync(cancellation.Token);
        await rule.Fired.WaitAsync(_cancellationToken);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => noop);
    }

    [Fact]
    public async Task Stall_before_reply_makes_the_client_time_out_although_the_server_stored_the_message()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = StartProxy();
        ProxyRule rule = proxy.AddRule(new ProxyRule("APPEND", ProxyAction.StallBeforeReply));
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        client.Timeout = 1000;
        TestMessage message = new TestMessageBuilder(9).Build();

        Exception? exception = await Record.ExceptionAsync(() => client.Inbox.AppendAsync(message.ToAppendRequest(), _cancellationToken));

        Assert.IsType<TimeoutException>(exception);
        await rule.Fired;
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken);
        Assert.Equal([message.MessageId], MessageIds(await seeder.GetFolderStateAsync("INBOX", _cancellationToken)));
    }

    [Fact]
    public async Task Stall_before_command_withholds_it_from_the_server_until_the_client_gives_up()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = StartProxy();
        ProxyRule rule = proxy.AddRule(new ProxyRule("APPEND", ProxyAction.StallBeforeCommand));
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);

        Task append = client.Inbox.AppendAsync(new TestMessageBuilder(10).Build().ToAppendRequest(), cancellation.Token);
        await rule.Fired.WaitAsync(_cancellationToken);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => append);
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken);
        Assert.Empty(MessageIds(await seeder.GetFolderStateAsync("INBOX", _cancellationToken)));
    }

    [Fact]
    public async Task Hidden_capabilities_force_mailkit_onto_its_fallback_path()
    {
        (ImapTestAccount account, UniqueId uid, string messageId) = await SeedOneMessageAsync();
        await using FaultProxy proxy = StartProxy();
        proxy.HideCapabilities("QRESYNC", "MOVE");
        using ImapClient direct = await account.ConnectAsync(_cancellationToken);
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);

        Assert.True(direct.Capabilities.Contains(ImapCapability.QuickResync));
        Assert.True(direct.Capabilities.Contains(ImapCapability.Move));
        Assert.False(client.Capabilities.Contains(ImapCapability.QuickResync));
        Assert.False(client.Capabilities.Contains(ImapCapability.Move));
        Assert.True(client.Capabilities.Contains(ImapCapability.CondStore));
        Assert.True(client.Capabilities.Contains(ImapCapability.UidPlus));
        // MailKit 只讀歡迎訊息與登入回應中的 [CAPABILITY ...]；另外直接送出 CAPABILITY 命令，確認未標記的回應也被改寫
        using (var raw = new TcpClient())
        {
            await raw.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
            using var reader = new StreamReader(raw.GetStream());
            await reader.ReadLineAsync(_cancellationToken);
            await raw.GetStream().WriteAsync(ProtocolBytes($"a LOGIN {account.UserName} {account.Password}\r\nb CAPABILITY\r\n"), _cancellationToken);
            string? capabilities;
            do
            {
                capabilities = await reader.ReadLineAsync(_cancellationToken);
            }
            while (capabilities is not null && !capabilities.StartsWith("* CAPABILITY ", StringComparison.Ordinal));

            Assert.NotNull(capabilities);
            Assert.Contains("CONDSTORE", capabilities.Split(' '));
        }

        TranscriptEntry[] serverLines = [.. proxy.Transcript.Entries.Where(e => e.Direction == TranscriptDirection.ServerToClient)];
        Assert.Contains(serverLines, e => e.Text.StartsWith("* CAPABILITY ", StringComparison.Ordinal));
        Assert.Contains(serverLines, e => e.Text.Contains("[CAPABILITY ", StringComparison.Ordinal));
        Assert.DoesNotContain(serverLines, e => e.Text.Split(' ', '[', ']').Any(token => token is "QRESYNC" or "MOVE"));

        IMailFolder archive = await client.GetFolderAsync("Archive", _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        await client.Inbox.MoveToAsync(uid, archive, _cancellationToken);

        IReadOnlyList<string> commands = proxy.Transcript.ClientCommands();
        Assert.DoesNotContain(commands, c => c.StartsWith("UID MOVE", StringComparison.Ordinal));
        Assert.Contains(commands, c => c.StartsWith("UID COPY", StringComparison.Ordinal));
        Assert.Contains(commands, c => c.StartsWith("UID EXPUNGE", StringComparison.Ordinal));
        Assert.DoesNotContain("EXPUNGE", commands);
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken);
        Assert.Equal([messageId], MessageIds(await seeder.GetFolderStateAsync("Archive", _cancellationToken)));
    }

    [Fact]
    public async Task Transcript_records_commands_masks_credentials_and_elides_literals()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = StartProxy();
        TestMessage message = new TestMessageBuilder(3).WithSubject("Literal content marker").Build();
        using (ImapClient sasl = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken))
        {
            UniqueId? uid = await sasl.Inbox.AppendAsync(message.ToAppendRequest(), _cancellationToken);
            await sasl.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
            await sasl.Inbox.AddFlagsAsync(uid!.Value, MessageFlags.Deleted, true, _cancellationToken);
            await sasl.Inbox.ExpungeAsync([uid.Value], _cancellationToken);
            await sasl.DisconnectAsync(true, _cancellationToken);
        }

        using (var login = new ImapClient())
        {
            await login.ConnectAsync(proxy.Host, proxy.Port, SecureSocketOptions.None, _cancellationToken);
            login.AuthenticationMechanisms.Clear();
            await login.AuthenticateAsync(account.UserName, account.Password, _cancellationToken);
            await login.DisconnectAsync(true, _cancellationToken);
        }

        IReadOnlyList<TranscriptEntry> entries = proxy.Transcript.Entries;
        Assert.DoesNotContain(entries, e => e.Text.Contains(account.Password, StringComparison.Ordinal));
        Assert.Contains("AUTHENTICATE PLAIN ***", proxy.Transcript.ClientCommands(1));
        Assert.Contains($"LOGIN {account.UserName} ***", proxy.Transcript.ClientCommands(2));

        TranscriptEntry literal = Assert.Single(entries, e => e.Kind == TranscriptEntryKind.Literal);
        Assert.Equal(TranscriptDirection.ClientToServer, literal.Direction);
        Assert.Matches(@"^<literal \d+ bytes>$", literal.Text);
        Assert.DoesNotContain(entries, e => e.Text.Contains("Literal content marker", StringComparison.Ordinal));

        IReadOnlyList<string> commands = proxy.Transcript.ClientCommands();
        Assert.Contains(commands, c => c.StartsWith("APPEND INBOX", StringComparison.Ordinal));
        Assert.Contains(commands, c => c.StartsWith("UID EXPUNGE", StringComparison.Ordinal));
        Assert.DoesNotContain("EXPUNGE", commands);
    }

    [Fact]
    public async Task Rule_can_target_one_of_several_concurrent_connections()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = StartProxy();
        using ImapClient first = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        using ImapClient second = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        ProxyRule rule = proxy.AddRule(new ProxyRule("NOOP", ProxyAction.CutBeforeCommand) { ConnectionId = 2, Repeat = true });

        await first.NoOpAsync(_cancellationToken);
        await AssertConnectionLostAsync(second, () => second.NoOpAsync(_cancellationToken));
        await first.NoOpAsync(_cancellationToken);

        Assert.Equal(new ProxyRuleFiring(2, "NOOP"), await rule.Fired);
        Assert.Equal(1, rule.FireCount);
        Assert.True(first.IsConnected);
    }

    [Fact]
    public async Task Idle_connection_sees_a_message_appended_on_a_second_connection()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = StartProxy();
        using ImapClient idler = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        using ImapClient writer = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await idler.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        var countChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        idler.Inbox.CountChanged += (_, _) => countChanged.TrySetResult();
        using var done = new CancellationTokenSource();

        Task idle = idler.IdleAsync(done.Token, _cancellationToken);
        await writer.Inbox.AppendAsync(new TestMessageBuilder(5).Build().ToAppendRequest(), _cancellationToken);
        await countChanged.Task.WaitAsync(TimeSpan.FromSeconds(30), _cancellationToken);
        await done.CancelAsync();
        await idle;

        Assert.Equal(1, idler.Inbox.Count);
        Assert.Contains("IDLE", proxy.Transcript.ClientCommands(1));
        Assert.Contains(proxy.Transcript.Entries, e => e is { ConnectionId: 1, Direction: TranscriptDirection.ClientToServer, Kind: TranscriptEntryKind.Line, Text: "DONE" });
        Assert.Contains(proxy.Transcript.ClientCommands(2), c => c.StartsWith("APPEND", StringComparison.Ordinal));
    }

    private static readonly TimeSpan TimerTolerance = TimeSpan.FromMilliseconds(20);

    private FaultProxy StartProxy() => FaultProxy.Start(fixture.Server.Host, fixture.Server.Port, ProxyProtocol.Imap);

    private async Task<(ImapTestAccount Account, UniqueId Uid, string MessageId)> SeedOneMessageAsync()
    {
        ImapTestAccount account = fixture.CreateAccount();
        TestMessage message = new TestMessageBuilder(100).Build();
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken);
        IReadOnlyList<UniqueId> uids = await seeder.AppendAsync("INBOX", [message], _cancellationToken);
        return (account, uids[0], message.MessageId!);
    }

    private static string?[] MessageIds(FolderState state) => [.. state.Messages.Select(m => m.MessageId)];

    private static byte[] ProtocolBytes(string text) => Encoding.ASCII.GetBytes(text);

    private static async Task AssertConnectionLostAsync(ImapClient client, Func<Task> operation)
    {
        Exception? exception = await Record.ExceptionAsync(operation);
        Assert.True(exception is ImapProtocolException or IOException, $"Expected a lost connection, got: {exception}");
        Assert.False(client.IsConnected);
    }
}
