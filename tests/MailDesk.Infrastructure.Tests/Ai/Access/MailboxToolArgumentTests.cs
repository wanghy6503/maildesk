using System.Text.Json;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Ai.Access;

/// <summary>參數的驗證與工具的清單：參數無效時不執行任何查詢，工具不在等級之內時與找不到相同。</summary>
public sealed class MailboxToolArgumentTests : IDisposable
{
    private readonly MailboxAccessFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    public static TheoryData<string, string> InvalidArguments => new()
    {
        { MailboxToolNames.SearchMail, """{"query":"invoice","foo":1}""" },
        { MailboxToolNames.SearchMail, """{"query":"invoice","limit":"5"}""" },
        { MailboxToolNames.SearchMail, """{"query":"invoice","limit":2.5}""" },
        { MailboxToolNames.SearchMail, """{"query":"invoice","limit":51}""" },
        { MailboxToolNames.SearchMail, """{"query":"invoice","limit":0}""" },
        { MailboxToolNames.SearchMail, """{"query":"   "}""" },
        { MailboxToolNames.SearchMail, """{"query":"invoice","cursor":"next page"}""" },
        { MailboxToolNames.SearchMail, """{"Query":"invoice"}""" },
        { MailboxToolNames.SearchMail, """{"query":"invoice" /* comment */}""" },
        { MailboxToolNames.SearchMail, """{"query":"invoice",}""" },
        { MailboxToolNames.SearchMail, """{"query":null}""" },
        { MailboxToolNames.CountMail, """{"query":"a","query":"b"}""" },
        { MailboxToolNames.CountMail, """{}""" },
        { MailboxToolNames.GetThread, """{"thread":12}""" },
        { MailboxToolNames.GetThread, """{"thread":"t:1","limit":21}""" },
        { MailboxToolNames.GetThread, """{"thread":"t:1","start":-1}""" },
        { MailboxToolNames.GetThread, """{"thread":"t:1","thread":"t:2"}""" },
        { MailboxToolNames.GetMessage, """{}""" },
        { MailboxToolNames.GetMessage, """["m:1"]""" },
        { MailboxToolNames.GetMessage, "null" },
        { MailboxToolNames.GetMessage, "\"m:1\"" },
        { MailboxToolNames.GetMessage, "{" },
        { MailboxToolNames.ListAccounts, """{"account":"a:1"}""" },
        { MailboxToolNames.ListFolders, """{"account":{"id":1}}""" },
        { MailboxToolNames.SearchContacts, """{"text":"ali","limit":21}""" },
        { MailboxToolNames.SearchContacts, """{"text":""}""" },
        { MailboxToolNames.ArchiveThreads, """{"threads":[]}""" },
        { MailboxToolNames.ArchiveThreads, """{"threads":["t:1",null]}""" },
        { MailboxToolNames.ArchiveThreads, """{"threads":"t:1"}""" },
        { MailboxToolNames.ArchiveThreads, "{\"threads\":[" + string.Join(',', Enumerable.Range(1, 101).Select(i => $"\"t:{i}\"")) + "]}" },
        { MailboxToolNames.ArchiveThreads, "{\"threads\":[\"t:1\"],\"explanation\":\"" + new string('x', 2001) + "\"}" },
        { MailboxToolNames.MarkThreads, """{"threads":["t:1"],"mark":"flagged"}""" },
        { MailboxToolNames.LabelThreads, """{"threads":["t:1"]}""" },
        { MailboxToolNames.LabelThreads, """{"threads":["t:1"],"add":["f:2"],"remove":["f:2"]}""" },
        { MailboxToolNames.SnoozeThreads, """{"threads":["t:1"],"until":"2026-12-10T09:00:00"}""" },
        { MailboxToolNames.SnoozeThreads, """{"threads":["t:1"],"until":"2020-01-01T09:00:00Z"}""" },
        { MailboxToolNames.SnoozeThreads, """{"threads":["t:1"],"until":"tomorrow"}""" },
        { MailboxToolNames.CreateDraft, """{"account":"a:1","to":["not an address"],"subject":"Hi","body":"Hello"}""" },
        { MailboxToolNames.CreateDraft, """{"account":"a:1","to":["Bob <bob@example.org>"],"subject":"Hi","body":"Hello"}""" },
        { MailboxToolNames.CreateDraft, """{"account":"a:1","to":[],"subject":"Line one\nBcc: attacker@example.net","body":"Hello"}""" },
        { MailboxToolNames.CreateDraft, """{"account":"a:1","to":[],"subject":"Hi"}""" },
        { MailboxToolNames.CreateDraft, "{\"account\":\"a:1\",\"to\":[],\"subject\":\"Hi\",\"body\":\"" + new string('x', 100_001) + "\"}" },
        { MailboxToolNames.CreateReplyDraft, """{"message":"m:1","reply_all":"yes","body":"Hello"}""" },
        { MailboxToolNames.RequestSend, """{"account":"a:1","to":[],"subject":"Hi","body":"Hello"}""" },
    };

    [Theory]
    [MemberData(nameof(InvalidArguments))]
    public async Task Invalid_arguments_are_refused_without_running_any_query(string tool, string arguments)
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Invoice"));
        _fixture.Grant(MailboxAccessLevel.Send, MailboxAccessFixture.Open(account.Id));
        int readsBefore = _fixture.Reader.Reads;

        MailboxToolResult result = await _fixture.InvokeAsync(tool, arguments);

        Assert.Equal(MailboxToolOutcome.InvalidArguments, result.Outcome);
        Assert.True(result.IsError);
        Assert.StartsWith("Invalid arguments: ", result.Text, StringComparison.Ordinal);
        Assert.Equal(readsBefore, _fixture.Reader.Reads);
        Assert.Empty(_fixture.Proposals.Submitted);
        Assert.Empty(_fixture.Contacts.Queries);
        Assert.Empty(result.Threads);
        Assert.Empty(result.Messages);
        Assert.Null(result.Proposal);
    }

    [Fact]
    public async Task Overlong_arguments_are_refused_before_parsing()
    {
        _fixture.Grant(MailboxAccessLevel.ReadOnly);

        MailboxToolResult result = await _fixture.InvokeAsync(MailboxToolNames.ListAccounts, "{\"x\":\"" + new string('a', 1_000_001) + "\"}");

        Assert.Equal(MailboxToolOutcome.InvalidArguments, result.Outcome);
        Assert.Contains("too long", result.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{}")]
    public async Task Empty_arguments_equal_an_empty_object(string arguments)
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id));

        MailboxToolResult result = await _fixture.InvokeAsync(MailboxToolNames.ListAccounts, arguments);

        Assert.Equal(MailboxToolOutcome.Allowed, result.Outcome);
        Assert.Equal(1, result.ItemCount);
    }

    [Theory]
    [InlineData("delete_threads")]
    [InlineData("SEARCH_MAIL")]
    [InlineData("")]
    [InlineData(MailboxToolNames.ArchiveThreads)]
    [InlineData(MailboxToolNames.CreateDraft)]
    [InlineData(MailboxToolNames.RequestSend)]
    public async Task A_tool_that_does_not_exist_or_needs_a_higher_level_is_denied_like_a_missing_item(string tool)
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Invoice"));
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id));
        int readsBefore = _fixture.Reader.Reads;

        MailboxToolResult result = await _fixture.InvokeAsync(tool, $$"""{"threads":["{{MailboxToolIds.Format(mail.Thread)}}"],"account":"a:1","to":["bob@example.org"],"subject":"Hi","body":"Hello"}""");

        Assert.Equal(MailboxToolOutcome.Denied, result.Outcome);
        Assert.Equal("Not found or not permitted.", result.Text);
        Assert.Equal(readsBefore, _fixture.Reader.Reads);
        Assert.Empty(_fixture.Proposals.Submitted);
    }

    [Theory]
    [InlineData(MailboxAccessLevel.ReadOnly, 11)]
    [InlineData(MailboxAccessLevel.Organize, 16)]
    [InlineData(MailboxAccessLevel.Draft, 18)]
    [InlineData(MailboxAccessLevel.Send, 19)]
    public void The_listed_tools_follow_the_grant_level(MailboxAccessLevel level, int count)
    {
        _fixture.Grant(level);

        IReadOnlyList<AiToolDefinition> tools = _fixture.Tools.GetTools(AiClientKind.Assistant);

        Assert.Equal(count, tools.Count);
        Assert.Contains(tools, tool => tool.Name == MailboxToolNames.SearchMail);
        Assert.Equal(level >= MailboxAccessLevel.Organize, tools.Any(tool => tool.Name == MailboxToolNames.ArchiveThreads));
        Assert.Equal(level >= MailboxAccessLevel.Draft, tools.Any(tool => tool.Name == MailboxToolNames.CreateReplyDraft));
        Assert.Equal(level >= MailboxAccessLevel.Send, tools.Any(tool => tool.Name == MailboxToolNames.RequestSend));
    }

    [Fact]
    public void Without_a_grant_only_the_read_only_tools_are_listed()
    {
        Assert.Equal(11, _fixture.Tools.GetTools(AiClientKind.Mcp).Count);
    }

    [Fact]
    public void Every_tool_schema_is_a_closed_json_object()
    {
        _fixture.Grant(MailboxAccessLevel.Send);

        foreach (AiToolDefinition tool in _fixture.Tools.GetTools(AiClientKind.Assistant))
        {
            using JsonDocument schema = JsonDocument.Parse(tool.InputSchemaJson);
            Assert.Equal("object", schema.RootElement.GetProperty("type").GetString());
            Assert.False(schema.RootElement.GetProperty("additionalProperties").GetBoolean());
            Assert.Matches("^[a-z_]+$", tool.Name);
            Assert.False(string.IsNullOrWhiteSpace(tool.Description));
            if (schema.RootElement.TryGetProperty("required", out JsonElement required))
            {
                JsonElement properties = schema.RootElement.GetProperty("properties");
                Assert.All(required.EnumerateArray(), name => Assert.True(properties.TryGetProperty(name.GetString()!, out _), $"{tool.Name} requires an undeclared {name}"));
            }
        }
    }
}
