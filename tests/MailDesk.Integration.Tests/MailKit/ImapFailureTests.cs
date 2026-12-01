using System.Net;
using System.Net.Sockets;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Replay;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>
/// IMAP 失敗語意：各種斷線、停滯、取消與逾時的例外型別、之後的連線狀態，以及伺服器端是否可能已經生效；
/// NO、BAD、BYE 回應的例外與可用資訊。
/// </summary>
public sealed class ImapFailureTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("cut before command", false)]
    [InlineData("cut before reply", true)]
    public async Task Lost_connection_around_a_store_throws_the_same_exception_whether_or_not_the_server_applied_it(string situation, bool applied)
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 1, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        ProxyAction action = situation == "cut before command" ? ProxyAction.CutBeforeCommand : ProxyAction.CutBeforeReply;
        ProxyRule rule = proxy.AddRule(new ProxyRule("UID STORE", action));
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);

        ImapProtocolException exception = await Assert.ThrowsAsync<ImapProtocolException>(
            () => client.Inbox.AddFlagsAsync(uids[0], MessageFlags.Flagged, true, _cancellationToken));
        await rule.Fired;

        // 兩種情況的例外完全相同，呼叫端無法分辨命令是否已經生效，只能重新連線後查詢
        Assert.Equal(ProtocolErrorType.UnexpectedDisconnect, exception.ErrorType);
        Assert.Equal("The IMAP server has unexpectedly disconnected.", exception.Message);
        Assert.False(client.IsConnected);
        Assert.False(client.IsAuthenticated);
        FolderState server = await account.StateAsync("INBOX", _cancellationToken);
        Assert.Equal(applied ? MessageFlags.Flagged : MessageFlags.None, server.Messages[0].Flags);
    }

    [Fact]
    public async Task Connection_refused_is_a_socket_exception_from_connect()
    {
        int closedPort;
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            closedPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        using var client = new ImapClient();

        SocketException exception = await Assert.ThrowsAsync<SocketException>(
            () => client.ConnectAsync("127.0.0.1", closedPort, SecureSocketOptions.None, _cancellationToken));

        Assert.Equal(SocketError.ConnectionRefused, exception.SocketErrorCode);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Connection_cut_in_the_middle_of_a_reply_throws_the_same_protocol_exception()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 3, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.AddRule(new ProxyRule("UID FETCH", ProxyAction.CutAfterReplyLines(1)));
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        ImapProtocolException exception = await Assert.ThrowsAsync<ImapProtocolException>(
            () => client.Inbox.FetchAsync([.. uids], MessageSummaryItems.Flags, _cancellationToken));

        Assert.Equal(ProtocolErrorType.UnexpectedDisconnect, exception.ErrorType);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Server_stall_with_a_client_timeout_throws_timeout_exception_and_disconnects()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 1, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        ProxyRule rule = proxy.AddRule(new ProxyRule("UID STORE", ProxyAction.StallBeforeReply));
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        client.Timeout = 500;

        await Assert.ThrowsAsync<TimeoutException>(() => client.Inbox.AddFlagsAsync(uids[0], MessageFlags.Flagged, true, _cancellationToken));
        await rule.Fired;

        // 命令已送達伺服器並生效，用戶端卻以逾時結束，而且連線已被 MailKit 中斷
        Assert.False(client.IsConnected);
        Assert.Equal(MessageFlags.Flagged, (await account.StateAsync("INBOX", _cancellationToken)).Messages[0].Flags);
    }

    [Fact]
    public async Task Cancelling_a_command_in_flight_disconnects_so_the_stream_cannot_be_desynchronized()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 1, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        ProxyRule rule = proxy.AddRule(new ProxyRule("UID STORE", ProxyAction.DelayReply(TimeSpan.FromMinutes(5))));
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);

        Task store = client.Inbox.AddFlagsAsync(uids[0], MessageFlags.Flagged, true, cancellation.Token);
        await rule.Fired.WaitAsync(_cancellationToken);
        await cancellation.CancelAsync();

        // 遲來的回覆不可能被下一個命令誤讀：MailKit 直接中斷連線，之後的命令在用戶端就被拒絕
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store);
        Assert.False(client.IsConnected);
        await Assert.ThrowsAsync<ServiceNotConnectedException>(() => client.NoOpAsync(_cancellationToken));
        Assert.Equal(MessageFlags.Flagged, (await account.StateAsync("INBOX", _cancellationToken)).Messages[0].Flags);
    }

    [Fact]
    public async Task Cancelling_while_the_command_is_withheld_from_the_server_also_disconnects_and_has_no_effect()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 1, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        ProxyRule rule = proxy.AddRule(new ProxyRule("UID STORE", ProxyAction.StallBeforeCommand));
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);

        Task store = client.Inbox.AddFlagsAsync(uids[0], MessageFlags.Flagged, true, cancellation.Token);
        await rule.Fired.WaitAsync(_cancellationToken);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store);
        Assert.False(client.IsConnected);
        Assert.Equal(MessageFlags.None, (await account.StateAsync("INBOX", _cancellationToken)).Messages[0].Flags);
    }

    [Fact]
    public async Task Token_cancelled_before_the_call_throws_without_touching_the_connection()
    {
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.NoOpAsync(cancelled.Token));

        Assert.True(client.IsConnected);
        Assert.DoesNotContain("NOOP", proxy.Transcript.ClientCommands());
        await client.NoOpAsync(_cancellationToken);
    }

    [Fact]
    public async Task Disconnected_client_object_can_connect_and_authenticate_again_but_folders_must_be_reopened()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.AddRule(new ProxyRule("NOOP", ProxyAction.CutBeforeCommand));
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        await Assert.ThrowsAsync<ImapProtocolException>(() => client.NoOpAsync(_cancellationToken));

        await client.ConnectAsync(proxy.Host, proxy.Port, SecureSocketOptions.None, _cancellationToken);
        await client.AuthenticateAsync(account.UserName, account.Password, _cancellationToken);

        Assert.True(client.IsAuthenticated);
        Assert.False(client.Inbox.IsOpen);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        await client.NoOpAsync(_cancellationToken);
    }

    [Fact]
    public async Task No_response_throws_imap_command_exception_with_the_response_code_and_keeps_the_connection()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        IMailFolder root = client.GetFolder(client.PersonalNamespaces[0]);
        IMailFolder first = (await root.CreateAsync("First", true, _cancellationToken))!;
        await root.CreateAsync("Second", true, _cancellationToken);

        ImapCommandException collision = await Assert.ThrowsAsync<ImapCommandException>(() => first.RenameAsync(root, "Second", _cancellationToken));
        await using (ImapSeeder other = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await other.DeleteFolderAsync("First", _cancellationToken);
        }

        ImapCommandException missing = await Assert.ThrowsAsync<ImapCommandException>(() => first.RenameAsync(root, "Third", _cancellationToken));

        Assert.Equal(ImapCommandResponse.No, collision.Response);
        Assert.StartsWith("Target mailbox already exists", collision.ResponseText, StringComparison.Ordinal);
        Assert.Equal(CommandErrorType.AlreadyExists, collision.ErrorType);
        Assert.False(collision.IsTransient);
        Assert.Contains(collision.ResponseCodes, c => c.Type == ImapResponseCodeType.AlreadyExists);

        // 不存在的資料夾：伺服器以 NO [NONEXISTENT] 拒絕時是 ErrorType 為 NotFound 的 ImapCommandException，
        // 以名稱向 LIST 查詢卻找不到時則是 FolderNotFoundException
        Assert.Equal(CommandErrorType.NotFound, missing.ErrorType);
        Assert.Contains(missing.ResponseCodes, c => c.Type == ImapResponseCodeType.NonExistent);
        await Assert.ThrowsAsync<FolderNotFoundException>(() => client.GetFolderAsync("Missing", _cancellationToken));
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task Creating_a_folder_that_already_exists_is_treated_as_success()
    {
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        IMailFolder root = client.GetFolder(client.PersonalNamespaces[0]);
        await root.CreateAsync("Projects", true, _cancellationToken);

        IMailFolder? again = await root.CreateAsync("Projects", true, _cancellationToken);

        // 伺服器回覆 NO [ALREADYEXISTS]，MailKit 不擲出例外，改以 LIST 取得並回傳既有的資料夾
        Assert.Equal("Projects", again?.FullName);
        Assert.Contains(proxy.Transcript.Entries, e => e.Text.Contains("NO [ALREADYEXISTS] Mailbox already exists", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("NO [UNAVAILABLE] Try again later", ImapCommandResponse.No, CommandErrorType.TemporaryFailure, true)]
    [InlineData("NO [INUSE] Mailbox is locked", ImapCommandResponse.No, CommandErrorType.InUse, true)]
    [InlineData("NO [SERVERBUG] Internal error", ImapCommandResponse.No, CommandErrorType.ServerError, false)]
    [InlineData("BAD Command unrecognized", ImapCommandResponse.Bad, CommandErrorType.InvalidCommand, false)]
    public async Task Command_failures_are_classified_by_response_and_response_code(string reply, ImapCommandResponse response, CommandErrorType errorType, bool transient)
    {
        ImapScript script = ImapScript.Parse(
            $"""
            S: * OK [CAPABILITY IMAP4rev1] Scripted server ready
            C: <tag> LOGIN alice@example.com <any>
            S: <tag> OK Logged in
            C: <tag> CAPABILITY
            S: * CAPABILITY IMAP4rev1
            S: <tag> OK Capability completed
            C: <tag> LIST "" ""
            S: * LIST (\Noselect) "/" ""
            S: <tag> OK Success
            C: <tag> LIST "" "INBOX"
            S: * LIST (\HasNoChildren) "/" "INBOX"
            S: <tag> OK Success
            C: <tag> STATUS INBOX (MESSAGES)
            S: <tag> {reply}
            C: <tag> NOOP
            S: <tag> OK Still here
            """);
        await using ScriptedImapServer server = ScriptedImapServer.Start(script);
        using ImapClient client = await LoginToScriptAsync(server);

        ImapCommandException exception = await Assert.ThrowsAsync<ImapCommandException>(() => client.Inbox.StatusAsync(StatusItems.Count, _cancellationToken));
        await client.NoOpAsync(_cancellationToken);

        Assert.Equal((response, errorType, transient), (exception.Response, exception.ErrorType, exception.IsTransient));
        Assert.True(client.IsConnected);
        await server.Completion;
    }

    [Fact]
    public async Task Bye_from_the_server_throws_protocol_exception_marked_server_disconnected()
    {
        ImapScript script = ImapScript.Parse(
            """
            S: * OK [CAPABILITY IMAP4rev1] Scripted server ready
            C: <tag> LOGIN alice@example.com <any>
            S: <tag> OK Logged in
            C: <tag> CAPABILITY
            S: * CAPABILITY IMAP4rev1
            S: <tag> OK Capability completed
            C: <tag> LIST "" ""
            S: * LIST (\Noselect) "/" ""
            S: <tag> OK Success
            C: <tag> LIST "" "INBOX"
            S: * LIST (\HasNoChildren) "/" "INBOX"
            S: <tag> OK Success
            C: <tag> NOOP
            S: * BYE Server shutting down for maintenance
            """);
        await using ScriptedImapServer server = ScriptedImapServer.Start(script);
        using ImapClient client = await LoginToScriptAsync(server);

        ImapProtocolException exception = await Assert.ThrowsAsync<ImapProtocolException>(() => client.NoOpAsync(_cancellationToken));

        Assert.Equal(ProtocolErrorType.ServerDisconnected, exception.ErrorType);
        Assert.Contains("Server shutting down for maintenance", exception.Message, StringComparison.Ordinal);
        Assert.False(client.IsConnected);
        await server.Completion;
    }

    private async Task<ImapClient> LoginToScriptAsync(ScriptedImapServer server)
    {
        var client = new ImapClient();
        await client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken);
        client.AuthenticationMechanisms.Clear();
        await client.AuthenticateAsync("alice@example.com", "fictional-password", _cancellationToken);
        return client;
    }
}
