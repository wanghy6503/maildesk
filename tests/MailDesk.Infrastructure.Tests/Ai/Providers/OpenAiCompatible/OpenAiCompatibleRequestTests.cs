using System.Text.Json.Nodes;
using MailDesk.Core.Ai;
using MailDesk.ProtocolTesting.Ai;

namespace MailDesk.Infrastructure.Tests.Ai.Providers.OpenAiCompatible;

/// <summary>OpenAI 相容配接器送出的請求：路徑、標頭、只有宣告的參數、對話的對應與基底網址的檢查。</summary>
public sealed class OpenAiCompatibleRequestTests : IAsyncDisposable
{
    private const string Schema = """{"type":"object","properties":{"points":{"type":"array","items":{"type":"string"}}},"required":["points"],"additionalProperties":false}""";
    private const string ToolSchema = """{"type":"object","properties":{"query":{"type":"string"}},"required":["query"]}""";

    private readonly OpenAiAdapterHarness _harness = new();

    public OpenAiCompatibleRequestTests()
    {
        _harness.Server.SetDefault(FakeOpenAiServer.ChatCompletionsPath, FakeAiResponse.EventStream(OpenAiPayloads.Text("OK"), OpenAiPayloads.Finish("stop"), OpenAiPayloads.Done));
    }

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Fact]
    public async Task A_streaming_request_posts_json_to_chat_completions_with_the_bearer_key()
    {
        await OpenAiAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming));

        FakeAiRequest request = Assert.Single(_harness.Server.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal(FakeOpenAiServer.ChatCompletionsPath, request.Path);
        Assert.Equal("Bearer " + OpenAiAdapterHarness.ApiKeyValue, request.Header("Authorization"));
        Assert.Equal("text/event-stream", request.Header("Accept"));
        Assert.Equal("application/json", request.Header("Content-Type"));
        Assert.Null(request.Header("Cookie"));
    }

    [Fact]
    public async Task Without_an_api_key_no_authorization_header_is_sent()
    {
        AiConnection connection = _harness.Connection(withKey: false);

        await OpenAiAdapterHarness.CollectAsync(_harness.Adapter.StreamAsync(
            connection,
            OpenAiAdapterHarness.Model(AiModelCapabilities.Streaming),
            OpenAiAdapterHarness.Request(),
            TestContext.Current.CancellationToken));

        Assert.Null(Assert.Single(_harness.Server.Requests).Header("Authorization"));
    }

    [Fact]
    public async Task Without_optional_capabilities_only_the_basic_parameters_are_sent()
    {
        // 請求帶了工具與 JSON 輸出、設定檔帶了推理強度，但能力都沒有宣告，所以一個也不送
        AiModelRequest request = OpenAiAdapterHarness.Request() with
        {
            Tools = [new AiToolDefinition("search_mail", "Searches mail.", ToolSchema)],
            Output = AiOutputFormat.Json("summary", Schema),
        };

        await OpenAiAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming, request));

        JsonObject body = Assert.Single(_harness.Server.Requests).Json;
        Assert.Equal(["max_tokens", "messages", "model", "stream"], Keys(body));
        Assert.Equal(OpenAiAdapterHarness.ModelId, (string?)body["model"]);
        Assert.True((bool?)body["stream"]);
        Assert.Equal(512, (int?)body["max_tokens"]);
    }

    [Fact]
    public async Task Every_declared_capability_adds_exactly_its_parameter()
    {
        AiModelRequest request = OpenAiAdapterHarness.Request() with
        {
            Tools = [new AiToolDefinition("search_mail", "Searches mail.", ToolSchema)],
            Output = AiOutputFormat.Json("summary", Schema),
        };
        AiModelCapabilities all = AiModelCapabilities.Streaming | AiModelCapabilities.StructuredOutput | AiModelCapabilities.ToolUse | AiModelCapabilities.UsageReporting;

        await OpenAiAdapterHarness.CollectAsync(_harness.Stream(all, request));

        JsonObject body = Assert.Single(_harness.Server.Requests).Json;
        Assert.Equal(["max_tokens", "messages", "model", "response_format", "stream", "stream_options", "tools"], Keys(body));
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse($$$"""{"type":"json_schema","json_schema":{"name":"summary","schema":{{{Schema}}},"strict":true}}"""),
            body["response_format"]));
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse($$$"""[{"type":"function","function":{"name":"search_mail","description":"Searches mail.","parameters":{{{ToolSchema}}}}}]"""),
            body["tools"]));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"include_usage":true}"""), body["stream_options"]));
    }

    [Fact]
    public async Task Structured_output_is_not_sent_when_the_request_asks_for_text()
    {
        await OpenAiAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming | AiModelCapabilities.StructuredOutput));

        Assert.False(Assert.Single(_harness.Server.Requests).Json.ContainsKey("response_format"));
    }

    [Fact]
    public async Task Tools_are_not_sent_when_the_request_has_none()
    {
        await OpenAiAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse));

        Assert.False(Assert.Single(_harness.Server.Requests).Json.ContainsKey("tools"));
    }

    [Fact]
    public async Task Usage_is_not_requested_without_streaming_even_when_declared()
    {
        _harness.Server.SetDefault(FakeOpenAiServer.ChatCompletionsPath, FakeAiResponse.Json(OpenAiPayloads.Completion("OK", "stop", usage: (3, 1))));

        await OpenAiAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.UsageReporting));

        FakeAiRequest request = Assert.Single(_harness.Server.Requests);
        Assert.Equal(["max_tokens", "messages", "model", "stream"], Keys(request.Json));
        Assert.False((bool?)request.Json["stream"]);
        Assert.Equal("application/json", request.Header("Accept"));
    }

    [Theory]
    [InlineData(AiTokenLimitField.MaxTokens, "max_tokens")]
    [InlineData(AiTokenLimitField.MaxCompletionTokens, "max_completion_tokens")]
    [InlineData(AiTokenLimitField.None, null)]
    public async Task The_output_limit_uses_the_field_named_by_the_model_settings(AiTokenLimitField field, string? expected)
    {
        await OpenAiAdapterHarness.CollectAsync(_harness.Adapter.StreamAsync(
            _harness.Connection(),
            OpenAiAdapterHarness.Model(AiModelCapabilities.Streaming, field),
            OpenAiAdapterHarness.Request(),
            TestContext.Current.CancellationToken));

        JsonObject body = Assert.Single(_harness.Server.Requests).Json;
        string[] limitFields = [.. Keys(body).Where(key => key is "max_tokens" or "max_completion_tokens")];
        Assert.Equal(expected is null ? [] : [expected], limitFields);
        if (expected is not null)
        {
            Assert.Equal(512, (int?)body[expected]);
        }
    }

    [Fact]
    public async Task The_conversation_maps_to_system_user_assistant_tool_calls_and_tool_results()
    {
        AiModelRequest request = new()
        {
            Instructions = "Answer only from the data.",
            Messages =
            [
                AiMessage.User("<email id=\"m1\">會議改到週三 😀</email>"),
                new AiMessage(AiRole.Assistant,
                [
                    new AiTextContent("Let me search."),
                    new AiToolCallContent("call_1", "search_mail", """{"query":"from:a@example.com"}"""),
                    new AiToolCallContent("call_2", "count_mail", """{"query":"is:unread"}"""),
                    new AiOpaqueContent(AiProviderKind.Anthropic, """{"type":"thinking","thinking":"hidden"}"""),
                ]),
                new AiMessage(AiRole.User,
                [
                    new AiToolResultContent("call_1", "t:1 from a@example.com", IsError: false),
                    new AiToolResultContent("call_2", "invalid query", IsError: true),
                ]),
                new AiMessage(AiRole.Assistant, [new AiToolCallContent("call_3", "get_thread", """{"thread":"t:1"}""")]),
                new AiMessage(AiRole.User,
                [
                    new AiToolResultContent("call_3", "thread text", IsError: false),
                    new AiTextContent("First part."),
                    new AiTextContent("Second part."),
                ]),
            ],
        };

        await OpenAiAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse, request));

        JsonNode expected = JsonNode.Parse("""
            [
              {"role":"system","content":"Answer only from the data."},
              {"role":"user","content":"<email id=\"m1\">會議改到週三 😀</email>"},
              {"role":"assistant","content":"Let me search.","tool_calls":[
                {"id":"call_1","type":"function","function":{"name":"search_mail","arguments":"{\"query\":\"from:a@example.com\"}"}},
                {"id":"call_2","type":"function","function":{"name":"count_mail","arguments":"{\"query\":\"is:unread\"}"}}]},
              {"role":"tool","tool_call_id":"call_1","content":"t:1 from a@example.com"},
              {"role":"tool","tool_call_id":"call_2","content":"invalid query"},
              {"role":"assistant","content":"","tool_calls":[
                {"id":"call_3","type":"function","function":{"name":"get_thread","arguments":"{\"thread\":\"t:1\"}"}}]},
              {"role":"tool","tool_call_id":"call_3","content":"thread text"},
              {"role":"user","content":[{"type":"text","text":"First part."},{"type":"text","text":"Second part."}]}
            ]
            """)!;
        FakeAiRequest received = Assert.Single(_harness.Server.Requests);
        Assert.True(JsonNode.DeepEquals(expected, received.Json["messages"]), received.Json["messages"]!.ToJsonString());

        // 中日韓文字以 UTF-8 原樣送出，不膨脹成跳脫序列；表情符號等基本平面以外的字元以跳脫序列送出，解碼後相同（上面的比較）
        Assert.Contains("會議改到週三", received.BodyText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_schema_that_is_not_json_is_rejected_before_anything_is_sent()
    {
        AiModelRequest request = OpenAiAdapterHarness.Request() with { Output = AiOutputFormat.Json("summary", "{not json") };

        Assert.ThrowsAny<ArgumentException>(() => _harness.Stream(AiModelCapabilities.StructuredOutput, request));
        Assert.Equal(0, _harness.Server.ConnectionCount);
    }

    [Theory]
    [InlineData("http://example.com/v1")]
    [InlineData("http://192.168.1.20:11434/v1")]
    [InlineData("http://10.0.0.5/v1")]
    [InlineData("http://[fe80::1]/v1")]
    [InlineData("ftp://127.0.0.1/v1")]
    [InlineData("https://user:pass@example.com/v1")]
    [InlineData("https://example.com/v1?key=1")]
    public async Task A_base_address_that_would_leak_data_is_refused_before_any_connection(string baseAddress)
    {
        var connection = new AiConnection(AiProviderKind.OpenAiCompatible, new Uri(baseAddress), new AiApiKey(OpenAiAdapterHarness.ApiKeyValue));

        Assert.Throws<ArgumentException>(() => _harness.Adapter.StreamAsync(
            connection,
            OpenAiAdapterHarness.Model(AiModelCapabilities.Streaming),
            OpenAiAdapterHarness.Request(),
            TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => _harness.Adapter.ListModelsAsync(connection, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_connection_for_another_provider_kind_is_refused()
    {
        var connection = new AiConnection(AiProviderKind.Anthropic, _harness.Server.BaseAddress, null);

        Assert.Throws<ArgumentException>(() => _harness.Adapter.StreamAsync(
            connection,
            OpenAiAdapterHarness.Model(AiModelCapabilities.Streaming),
            OpenAiAdapterHarness.Request(),
            TestContext.Current.CancellationToken));
        Assert.Equal(0, _harness.Server.ConnectionCount);
    }

    [Fact]
    public async Task A_base_address_with_a_trailing_slash_still_targets_chat_completions()
    {
        var connection = new AiConnection(AiProviderKind.OpenAiCompatible, new Uri(_harness.Server.BaseAddress.AbsoluteUri + "/"), null);

        await OpenAiAdapterHarness.CollectAsync(_harness.Adapter.StreamAsync(
            connection,
            OpenAiAdapterHarness.Model(AiModelCapabilities.Streaming),
            OpenAiAdapterHarness.Request(),
            TestContext.Current.CancellationToken));

        Assert.Equal(FakeOpenAiServer.ChatCompletionsPath, Assert.Single(_harness.Server.Requests).Path);
    }

    private static string[] Keys(JsonObject body) => [.. body.Select(pair => pair.Key).Order(StringComparer.Ordinal)];
}
