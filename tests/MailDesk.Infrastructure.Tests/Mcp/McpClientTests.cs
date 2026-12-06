using Dapper;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Infrastructure.Mcp;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Ai.Access;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace MailDesk.Infrastructure.Tests.Mcp;

/// <summary>
/// 以官方 SDK 的 MCP 用戶端經由 HTTP 連到伺服器，工具是真正的信箱工具與郵件資料庫：初始化、列出工具、搜尋與讀取授權的郵件、
/// 草稿與寄送要求只建立提案、未授權的帳號與找不到相同、稽核記下 MCP 的工作階段。
/// </summary>
public sealed class McpClientTests : IAsyncLifetime
{
    private const string Token = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";
    private const string Denied = "Not found or not permitted.";

    private readonly MailboxAccessFixture _fixture = new();
    private McpHttpHost _host = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _host = await McpHttpHost.StartAsync(0, _fixture.Tools, () => Token, NullLoggerFactory.Instance, null, Cancel);

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _fixture.Dispose();
    }

    [Fact]
    public async Task An_mcp_client_reads_granted_mail_and_can_only_propose_drafts_and_sending()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        ImapAccount other = await _fixture.ImapAccountAsync("private@example.net", "Private");
        StoredMessage report = await _fixture.DeliverAsync(
            account.Id,
            account.Inbox,
            new TestMail("Quarterly report") { MessageId = "<report@example.com>", Body = "The figures are attached." });
        StoredMessage reply = await _fixture.DeliverAsync(
            account.Id,
            account.Inbox,
            new TestMail("Re: Quarterly report") { InReplyTo = "<report@example.com>", Body = "Thanks, looks good.", Minute = 5 });
        StoredMessage hidden = await _fixture.DeliverAsync(other.Id, other.Inbox, new TestMail("Private report") { Body = "Not for agents." });
        _fixture.Grant(AiClientKind.Mcp, MailboxAccessLevel.Send, MailboxAccessFixture.Open(account.Id, account.Junk, account.Trash));
        long operations = OperationCount();

        await using McpClient client = await ConnectAsync("Test agent");

        Assert.Equal("MailDesk", client.ServerInfo?.Name);
        ServerCapabilities capabilities = Assert.IsType<ServerCapabilities>(client.ServerCapabilities);
        Assert.NotNull(capabilities.Tools);
        Assert.Null(capabilities.Prompts);
        Assert.Null(capabilities.Resources);
        Assert.False(string.IsNullOrEmpty(client.SessionId));

        IList<McpClientTool> tools = await client.ListToolsAsync(cancellationToken: Cancel);
        Assert.Equal(_fixture.Tools.GetTools(AiClientKind.Mcp).Select(tool => tool.Name), tools.Select(tool => tool.Name));
        Assert.Contains(tools, tool => tool.Name == MailboxToolNames.RequestSend);

        CallToolResult search = await CallAsync(client, MailboxToolNames.SearchMail, new() { ["query"] = "report" });
        Assert.False(search.IsError);
        Assert.Contains(MailboxToolIds.Format(report.Thread), Text(search), StringComparison.Ordinal);
        Assert.Contains("Quarterly report", Text(search), StringComparison.Ordinal);
        Assert.DoesNotContain("Private report", Text(search), StringComparison.Ordinal);

        CallToolResult thread = await CallAsync(client, MailboxToolNames.GetThread, new() { ["thread"] = MailboxToolIds.Format(report.Thread) });
        Assert.False(thread.IsError);
        Assert.Contains("The figures are attached.", Text(thread), StringComparison.Ordinal);
        Assert.Contains(MailboxToolIds.Format(reply.Id), Text(thread), StringComparison.Ordinal);

        CallToolResult draft = await CallAsync(client, MailboxToolNames.CreateDraft, new()
        {
            ["account"] = MailboxToolIds.Format(account.Id),
            ["to"] = new[] { "bob@example.com" },
            ["subject"] = "Report",
            ["body"] = "Here is the summary.",
        });
        Assert.False(draft.IsError);
        Assert.StartsWith("Created proposal p:1 ", Text(draft), StringComparison.Ordinal);

        CallToolResult send = await CallAsync(client, MailboxToolNames.RequestSend, new()
        {
            ["account"] = MailboxToolIds.Format(account.Id),
            ["to"] = new[] { "bob@example.com" },
            ["subject"] = "Report",
            ["body"] = "Sending the summary.",
        });
        Assert.False(send.IsError);
        Assert.StartsWith("Created proposal p:2 ", Text(send), StringComparison.Ordinal);

        // 寄送要求只是一個待確認的提案：沒有任何操作、草稿或寄送
        Assert.Equal([AiProposalKind.CreateDraft, AiProposalKind.RequestSend], _fixture.Proposals.Submitted.Select(request => request.Kind));
        Assert.All(_fixture.Proposals.Submitted, request => Assert.Equal(new AiProposalOrigin(AiClientKind.Mcp, client.SessionId!, "Test agent"), request.Origin));
        Assert.Equal(operations, OperationCount());

        CallToolResult otherAccount = await CallAsync(client, MailboxToolNames.SearchMail, new() { ["query"] = "report", ["account"] = MailboxToolIds.Format(other.Id) });
        CallToolResult otherThread = await CallAsync(client, MailboxToolNames.GetThread, new() { ["thread"] = MailboxToolIds.Format(hidden.Thread) });
        CallToolResult missingThread = await CallAsync(client, MailboxToolNames.GetThread, new() { ["thread"] = "t:999999" });
        Assert.True(otherAccount.IsError);
        Assert.Equal(Denied, Text(otherAccount));
        Assert.True(otherThread.IsError);
        Assert.Equal(Denied, Text(otherThread));
        Assert.Equal(Text(missingThread), Text(otherThread));

        IReadOnlyList<AiAccessAuditEntry> audit = [.. (await _fixture.AuditAsync()).Reverse()];
        Assert.All(audit, entry => Assert.Equal((AiClientKind.Mcp, client.SessionId), (entry.Client, entry.SessionId)));
        Assert.Equal(
            [
                (MailboxToolNames.SearchMail, MailboxToolOutcome.Allowed),
                (MailboxToolNames.GetThread, MailboxToolOutcome.Allowed),
                (MailboxToolNames.CreateDraft, MailboxToolOutcome.ProposalCreated),
                (MailboxToolNames.RequestSend, MailboxToolOutcome.ProposalCreated),
                (MailboxToolNames.SearchMail, MailboxToolOutcome.Denied),
                (MailboxToolNames.GetThread, MailboxToolOutcome.Denied),
                (MailboxToolNames.GetThread, MailboxToolOutcome.Denied),
            ],
            audit.Select(entry => (entry.Tool, entry.Outcome)));
    }

    [Fact]
    public async Task The_tools_and_their_effect_follow_the_mcp_grant_not_the_assistant_grant()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Hello") { Body = "Hi." });
        _fixture.Grant(AiClientKind.Assistant, MailboxAccessLevel.Send, MailboxAccessFixture.Open(account.Id));
        _fixture.Grant(AiClientKind.Mcp, MailboxAccessLevel.ReadOnly);

        await using McpClient client = await ConnectAsync("Read only agent");
        IList<McpClientTool> tools = await client.ListToolsAsync(cancellationToken: Cancel);
        CallToolResult accounts = await CallAsync(client, MailboxToolNames.ListAccounts, []);
        CallToolResult archive = await CallAsync(client, MailboxToolNames.ArchiveThreads, new() { ["threads"] = new[] { MailboxToolIds.Format(mail.Thread) } });

        Assert.DoesNotContain(tools, tool => tool.Name is MailboxToolNames.ArchiveThreads or MailboxToolNames.CreateDraft or MailboxToolNames.RequestSend);
        Assert.False(accounts.IsError);
        Assert.DoesNotContain("me@example.com", Text(accounts), StringComparison.Ordinal);
        Assert.True(archive.IsError);
        Assert.Equal(Denied, Text(archive));
        Assert.Empty(_fixture.Proposals.Submitted);
    }

    [Fact]
    public async Task Each_client_session_is_its_own_proposal_scope()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Hello") { Body = "Hi." });
        _fixture.Grant(AiClientKind.Mcp, MailboxAccessLevel.Organize, MailboxAccessFixture.Open(account.Id));

        await using McpClient first = await ConnectAsync("First agent");
        await using McpClient second = await ConnectAsync("Second agent");
        CallToolResult created = await CallAsync(first, MailboxToolNames.ArchiveThreads, new() { ["threads"] = new[] { MailboxToolIds.Format(mail.Thread) } });
        CallToolResult own = await CallAsync(first, MailboxToolNames.GetProposalStatus, new() { ["proposal"] = "p:1" });
        CallToolResult foreign = await CallAsync(second, MailboxToolNames.GetProposalStatus, new() { ["proposal"] = "p:1" });

        Assert.False(created.IsError);
        Assert.NotEqual(first.SessionId, second.SessionId);
        Assert.Equal("First agent", Assert.Single(_fixture.Proposals.Submitted).Origin.DisplayName);
        Assert.False(own.IsError);
        Assert.True(foreign.IsError);
        Assert.Equal(Denied, Text(foreign));
    }

    private Task<McpClient> ConnectAsync(string name)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = McpHttp.Endpoint(_host.Port),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + Token },
        });
        return McpClient.CreateAsync(transport, new McpClientOptions { ClientInfo = new Implementation { Name = name, Version = "1.0" } }, NullLoggerFactory.Instance, Cancel);
    }

    private static async Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments) =>
        await client.CallToolAsync(tool, arguments, cancellationToken: Cancel);

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    private long OperationCount() => _fixture.Storage.Connection.ExecuteScalar<long>("SELECT count(*) FROM operation");
}
