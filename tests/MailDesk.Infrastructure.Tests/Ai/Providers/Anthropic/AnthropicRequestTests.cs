using System.Text;
using System.Text.Json.Nodes;
using MailDesk.Core.Ai;
using MailDesk.ProtocolTesting.Ai;
using static MailDesk.ProtocolTesting.Ai.AnthropicPayloads;

namespace MailDesk.Infrastructure.Tests.Ai.Providers.Anthropic;

/// <summary>Anthropic 配接器送出的請求：只送宣告的參數、標頭、訊息的對應，以及不透明內容原樣送回。</summary>
public sealed class AnthropicRequestTests : IAsyncDisposable
{
    private const string Path = FakeAnthropicServer.MessagesPath;
    private const AiModelCapabilities Everything =
        AiModelCapabilities.Streaming | AiModelCapabilities.StructuredOutput | AiModelCapabilities.ToolUse | AiModelCapabilities.UsageReporting;

    private const string SearchSchema = """{"type":"object","properties":{"query":{"type":"string","description":"查詢"}},"required":["query"],"additionalProperties":false,"$defs":{"unused":{"type":"string"}}}""";
    private const string ResultSchema = """{"type":"object","properties":{"summary":{"type":"string"}},"required":["summary"],"additionalProperties":false}""";

    private static readonly string[] ForbiddenFields = ["temperature", "top_p", "top_k", "thinking", "tool_choice", "stop_sequences", "metadata", "service_tier", "speed"];

    private readonly AnthropicAdapterHarness _harness = new();

    public AnthropicRequestTests()
    {
        _harness.Server.SetDefault(Path, Stream(MessageStart(), TextStart(0), TextDelta(0, "OK"), BlockStop(0), MessageDelta("end_turn"), MessageStop()));
    }

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Fact]
    public async Task A_plain_request_sends_only_the_model_limit_instructions_messages_and_stream()
    {
        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming | AiModelCapabilities.UsageReporting));

        FakeAiRequest request = Assert.Single(_harness.Server.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal(Path, request.Path);
        Assert.Equal(["max_tokens", "messages", "model", "stream", "system"], request.Json.Select(field => field.Key).Order(StringComparer.Ordinal));
        Assert.Equal(AnthropicAdapterHarness.ModelId, (string?)request.Json["model"]);
        Assert.Equal(512, (int?)request.Json["max_tokens"]);
        Assert.Equal("You are a careful assistant.", (string?)request.Json["system"]);
        Assert.True((bool?)request.Json["stream"]);
        AssertJsonEqual("""[{"role":"user","content":[{"type":"text","text":"Summarize the email."}]}]""", request.Json["messages"]);
        Assert.Null(request.Header("anthropic-beta"));
    }

    [Fact]
    public async Task The_key_is_sent_only_as_the_sdk_authorization_header()
    {
        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming));

        FakeAiRequest request = Assert.Single(_harness.Server.Requests);
        Assert.Equal("Bearer " + AnthropicAdapterHarness.ApiKeyValue, request.Header("Authorization"));
        Assert.Null(request.Header("x-api-key"));
        Assert.NotNull(request.Header("anthropic-version"));
        Assert.Equal("0", request.Header("x-stainless-retry-count"));
    }

    [Fact]
    public async Task Even_with_every_capability_and_option_no_sampling_thinking_or_forced_tool_choice_is_sent()
    {
        var model = new AiModelSettings(AnthropicAdapterHarness.ModelId, Everything, 4096, AiEffort.Max, RefusalFallback: true);
        var request = new AiModelRequest
        {
            Instructions = "Answer in JSON.",
            Messages = [AiMessage.User("Find the invoice.")],
            Tools = [new AiToolDefinition("search_mail", "Search the mailbox.", SearchSchema)],
            Output = AiOutputFormat.Json("result", ResultSchema),
        };

        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(model, request));

        JsonObject body = Assert.Single(_harness.Server.Requests).Json;
        Assert.All(ForbiddenFields, field => Assert.False(body.ContainsKey(field), field));
        Assert.All(body["tools"]!.AsArray(), tool => Assert.Equal(["description", "input_schema", "name"], tool!.AsObject().Select(field => field.Key).Order(StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData(AiEffort.Low, "low")]
    [InlineData(AiEffort.Medium, "medium")]
    [InlineData(AiEffort.High, "high")]
    [InlineData(AiEffort.ExtraHigh, "xhigh")]
    [InlineData(AiEffort.Max, "max")]
    public async Task Effort_is_sent_in_the_output_config_only_when_set(AiEffort effort, string expected)
    {
        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(new AiModelSettings(AnthropicAdapterHarness.ModelId, AiModelCapabilities.Streaming, 512, effort)));
        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(new AiModelSettings(AnthropicAdapterHarness.ModelId, AiModelCapabilities.Streaming, 512)));

        AssertJsonEqual($$"""{"effort":"{{expected}}"}""", _harness.Server.Requests[0].Json["output_config"]);
        Assert.False(_harness.Server.Requests[1].Json.ContainsKey("output_config"));
    }

    [Fact]
    public async Task Structured_output_is_sent_unchanged_only_when_declared_and_requested()
    {
        var json = new AiModelRequest { Instructions = "Answer in JSON.", Messages = [AiMessage.User("Summarize.")], Output = AiOutputFormat.Json("result", ResultSchema) };
        var text = json with { Output = AiOutputFormat.Text };

        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming | AiModelCapabilities.StructuredOutput, json));
        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming, json));
        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming | AiModelCapabilities.StructuredOutput, text));

        AssertJsonEqual($$$"""{"format":{"type":"json_schema","schema":{{{ResultSchema}}}}}""", _harness.Server.Requests[0].Json["output_config"]);
        Assert.False(_harness.Server.Requests[1].Json.ContainsKey("output_config"));
        Assert.False(_harness.Server.Requests[2].Json.ContainsKey("output_config"));
    }

    [Fact]
    public async Task Effort_and_structured_output_share_one_output_config()
    {
        var model = new AiModelSettings(AnthropicAdapterHarness.ModelId, AiModelCapabilities.Streaming | AiModelCapabilities.StructuredOutput, 512, AiEffort.Low);
        var request = new AiModelRequest { Instructions = "Answer in JSON.", Messages = [AiMessage.User("Summarize.")], Output = AiOutputFormat.Json("result", ResultSchema) };

        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(model, request));

        AssertJsonEqual($$$"""{"effort":"low","format":{"type":"json_schema","schema":{{{ResultSchema}}}}}""", Assert.Single(_harness.Server.Requests).Json["output_config"]);
    }

    [Fact]
    public async Task Tools_are_sent_with_their_schema_unchanged_only_when_declared_and_present()
    {
        var request = AnthropicAdapterHarness.Request() with
        {
            Tools = [new AiToolDefinition("search_mail", "Search the mailbox.", SearchSchema), new AiToolDefinition("list_folders", string.Empty, """{"type":"object","properties":{}}""")],
        };

        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse, request));
        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming, request));
        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse));

        AssertJsonEqual(
            $$$"""
            [
              {"name":"search_mail","description":"Search the mailbox.","input_schema":{{{SearchSchema}}}},
              {"name":"list_folders","input_schema":{"type":"object","properties":{} } }
            ]
            """,
            _harness.Server.Requests[0].Json["tools"]);
        Assert.False(_harness.Server.Requests[1].Json.ContainsKey("tools"));
        Assert.False(_harness.Server.Requests[2].Json.ContainsKey("tools"));
    }

    [Fact]
    public async Task Refusal_fallback_sends_the_default_fallbacks_with_its_beta_header_only_when_enabled()
    {
        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(new AiModelSettings(AnthropicAdapterHarness.ModelId, AiModelCapabilities.Streaming, 512, RefusalFallback: true)));
        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(new AiModelSettings(AnthropicAdapterHarness.ModelId, AiModelCapabilities.Streaming, 512, RefusalFallback: false)));

        FakeAiRequest enabled = _harness.Server.Requests[0];
        Assert.Equal("default", (string?)enabled.Json["fallbacks"]);
        Assert.Equal("server-side-fallback-2026-07-01", enabled.Header("anthropic-beta"));
        FakeAiRequest disabled = _harness.Server.Requests[1];
        Assert.False(disabled.Json.ContainsKey("fallbacks"));
        Assert.Null(disabled.Header("anthropic-beta"));
    }

    [Fact]
    public async Task Tool_results_come_first_in_the_user_message_and_carry_the_error_flag()
    {
        var request = AnthropicAdapterHarness.Request() with
        {
            Messages =
            [
                AiMessage.User("Find it."),
                new AiMessage(AiRole.Assistant, [new AiToolCallContent("toolu_a", "search_mail", """{"query":"a"}"""), new AiToolCallContent("toolu_b", "search_mail", """{"query":"b"}""")]),
                new AiMessage(AiRole.User, [new AiTextContent("Here are the results."), new AiToolResultContent("toolu_a", "3 messages", IsError: false), new AiTextContent(string.Empty), new AiToolResultContent("toolu_b", "Folder not found", IsError: true)]),
            ],
        };

        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse, request));

        AssertJsonEqual(
            """
            [
              {"role":"user","content":[{"type":"text","text":"Find it."}]},
              {"role":"assistant","content":[
                {"type":"tool_use","id":"toolu_a","name":"search_mail","input":{"query":"a"}},
                {"type":"tool_use","id":"toolu_b","name":"search_mail","input":{"query":"b"}}]},
              {"role":"user","content":[
                {"type":"tool_result","tool_use_id":"toolu_a","content":"3 messages"},
                {"type":"tool_result","tool_use_id":"toolu_b","content":"Folder not found","is_error":true},
                {"type":"text","text":"Here are the results."}]}
            ]
            """,
            Assert.Single(_harness.Server.Requests).Json["messages"]);
    }

    [Fact]
    public async Task The_opaque_content_of_an_answer_is_sent_back_unchanged_byte_for_byte()
    {
        const string thinking = "先確認會議時間 + 地點／\"引號\" \\ é 😀\n第二行";
        const string signature = "EqQBCkgIARABGAIiQL+/Zm9vYmFy+/9x==";
        _harness.Server.Enqueue(Path, Stream(
            MessageStart(),
            ThinkingStart(0),
            ThinkingDelta(0, thinking[..5]),
            ThinkingDelta(0, thinking[5..]),
            SignatureDelta(0, signature),
            BlockStop(0),
            TextStart(1),
            TextDelta(1, "I will search."),
            BlockStop(1),
            ToolUseStart(2, "toolu_01", "search_mail"),
            InputJsonDelta(2, "{\"query\": \"週三 會議\"}"),
            BlockStop(2),
            MessageDelta("tool_use"),
            MessageStop()).SplitEvery(3));
        List<AiStreamEvent> first = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse));
        AiResponseCompleted completed = AnthropicAdapterHarness.AssertCompleted(first[^1], AiFinishReason.ToolUse);
        string opaque = AnthropicAdapterHarness.Opaque(completed).Json;

        var followUp = AnthropicAdapterHarness.Request() with
        {
            Messages = [AiMessage.User("Summarize the email."), completed.AssistantMessage, new AiMessage(AiRole.User, [new AiToolResultContent("toolu_01", "2 messages", IsError: false)])],
        };
        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse, followUp));

        FakeAiRequest sent = _harness.Server.Requests[1];

        // SDK 原樣寫出不透明內容的位元組，沒有重新編碼，也沒有另外加入訊息中的文字與工具呼叫
        Assert.True(sent.Body.AsSpan().IndexOf(Encoding.UTF8.GetBytes("\"content\":" + opaque)) >= 0, sent.BodyText);
        JsonArray content = sent.Json["messages"]![1]!["content"]!.AsArray();
        AssertJsonEqual(opaque, content);
        Assert.Equal(3, content.Count);
        Assert.Equal(Encoding.UTF8.GetBytes(thinking), Encoding.UTF8.GetBytes((string)content[0]!["thinking"]!));
        Assert.Equal(Encoding.UTF8.GetBytes(signature), Encoding.UTF8.GetBytes((string)content[0]!["signature"]!));
    }

    [Fact]
    public async Task An_assistant_message_without_opaque_content_is_built_from_its_text_and_tool_calls()
    {
        var request = AnthropicAdapterHarness.Request() with
        {
            Messages =
            [
                AiMessage.User("Find it."),
                new AiMessage(AiRole.Assistant,
                [
                    new AiOpaqueContent(AiProviderKind.OpenAiCompatible, "not used by this adapter"),
                    new AiTextContent("Searching."),
                    new AiToolCallContent("toolu_a", "search_mail", """{"query":"a"}"""),
                ]),
                new AiMessage(AiRole.User, [new AiToolResultContent("toolu_a", "none", IsError: false)]),
            ],
        };

        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse, request));

        AssertJsonEqual(
            """[{"type":"text","text":"Searching."},{"type":"tool_use","id":"toolu_a","name":"search_mail","input":{"query":"a"}}]""",
            Assert.Single(_harness.Server.Requests).Json["messages"]![1]!["content"]);
    }

    [Fact]
    public async Task Empty_instructions_send_no_system_field()
    {
        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming, AnthropicAdapterHarness.Request() with { Instructions = string.Empty }));

        Assert.False(Assert.Single(_harness.Server.Requests).Json.ContainsKey("system"));
    }

    [Fact]
    public async Task A_base_address_with_a_path_keeps_the_path()
    {
        var connection = new AiConnection(AiProviderKind.Anthropic, _harness.Server.Url("/gateway/anthropic/"), new AiApiKey(AnthropicAdapterHarness.ApiKeyValue));
        _harness.Server.SetDefault("/gateway/anthropic" + Path, Stream(MessageStart(), MessageDelta("end_turn"), MessageStop()));

        await AnthropicAdapterHarness.CollectAsync(_harness.Adapter.StreamAsync(
            connection,
            AnthropicAdapterHarness.Model(AiModelCapabilities.Streaming),
            AnthropicAdapterHarness.Request(),
            TestContext.Current.CancellationToken));

        Assert.Equal("/gateway/anthropic" + Path, Assert.Single(_harness.Server.Requests).Path);
    }

    [Fact]
    public void Invalid_connections_are_rejected_before_anything_is_sent()
    {
        AiApiKey key = new(AnthropicAdapterHarness.ApiKeyValue);
        AiConnection[] connections =
        [
            new(AiProviderKind.OpenAiCompatible, _harness.Server.BaseAddress, key),
            new(AiProviderKind.Anthropic, new Uri("http://api.example.com"), key),
            new(AiProviderKind.Anthropic, new Uri("https://user:secret@api.example.com"), key),
            new(AiProviderKind.Anthropic, new Uri("https://api.example.com/?key=1"), key),
            new(AiProviderKind.Anthropic, new Uri("https://api.example.com/#fragment"), key),
            new(AiProviderKind.Anthropic, new Uri("ftp://api.example.com"), key),
        ];

        Assert.All(connections, connection => Assert.Throws<ArgumentException>(() => _harness.Adapter.StreamAsync(
            connection,
            AnthropicAdapterHarness.Model(AiModelCapabilities.Streaming),
            AnthropicAdapterHarness.Request(),
            TestContext.Current.CancellationToken)));
        Assert.Equal(0, _harness.Server.ConnectionCount);
    }

    [Fact]
    public void Invalid_requests_are_rejected_before_anything_is_sent()
    {
        AiModelRequest valid = AnthropicAdapterHarness.Request();
        AiModelRequest[] requests =
        [
            valid with { Tools = [new AiToolDefinition("broken", "Broken.", "{not json")] },
            valid with { Tools = [new AiToolDefinition("array", "Array.", "[]")] },
            valid with { Output = AiOutputFormat.Json("result", "\"text\"") },
            valid with { Messages = [new AiMessage(AiRole.User, [new AiToolCallContent("toolu_a", "search_mail", "{}")])] },
            valid with { Messages = [AiMessage.User("q"), new AiMessage(AiRole.Assistant, [new AiToolResultContent("toolu_a", "x", IsError: false)])] },
            valid with { Messages = [AiMessage.User("q"), new AiMessage(AiRole.Assistant, [new AiToolCallContent("toolu_a", "search_mail", "[1]")])] },
            valid with { Messages = [AiMessage.User("q"), new AiMessage(AiRole.Assistant, [new AiOpaqueContent(AiProviderKind.Anthropic, "{\"type\":\"text\"}")])] },
            valid with { Messages = [AiMessage.User("q"), new AiMessage(AiRole.Assistant, [new AiOpaqueContent(AiProviderKind.Anthropic, "[\"text\"]")])] },
            valid with { Messages = [AiMessage.User("q"), new AiMessage(AiRole.Assistant, [new AiOpaqueContent(AiProviderKind.Anthropic, "not json")])] },
        ];

        Assert.All(requests, request => Assert.Throws<ArgumentException>(() => _harness.Adapter.StreamAsync(
            _harness.Connection(),
            AnthropicAdapterHarness.Model(Everything),
            request,
            TestContext.Current.CancellationToken)));
        Assert.Equal(0, _harness.Server.ConnectionCount);
    }

    private static void AssertJsonEqual(string expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), $"Expected {expected} but got {actual?.ToJsonString()}.");
}
