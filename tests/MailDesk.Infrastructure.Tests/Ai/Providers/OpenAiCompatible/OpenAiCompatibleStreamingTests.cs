using System.Text;
using MailDesk.Core.Ai;
using MailDesk.ProtocolTesting.Ai;

namespace MailDesk.Infrastructure.Tests.Ai.Providers.OpenAiCompatible;

/// <summary>
/// OpenAI 相容配接器的回應：事件的對應、工具呼叫的累積、用量、一般請求，
/// 以及串流的切割、換行、取消、斷線與中途錯誤。
/// </summary>
public sealed class OpenAiCompatibleStreamingTests : IAsyncDisposable
{
    private const AiModelCapabilities Streaming = AiModelCapabilities.Streaming;
    private const string Path = FakeOpenAiServer.ChatCompletionsPath;

    private readonly OpenAiAdapterHarness _harness = new();

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Fact]
    public async Task A_streamed_answer_produces_text_deltas_usage_and_a_completion_with_the_response_model()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(
            OpenAiPayloads.Role(),
            OpenAiPayloads.Text("會議"),
            OpenAiPayloads.Text("改到週三 😀"),
            OpenAiPayloads.Finish("stop"),
            OpenAiPayloads.Usage(12, 5),
            OpenAiPayloads.Done));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming | AiModelCapabilities.UsageReporting));

        Assert.Equal(4, events.Count);
        Assert.Equal(new AiTextDelta("會議"), events[0]);
        Assert.Equal(new AiTextDelta("改到週三 😀"), events[1]);
        Assert.Equal(new AiUsageReported(new AiUsage(12, 5)), events[2]);
        OpenAiAdapterHarness.AssertCompleted(events[3], AiFinishReason.EndTurn, new AiTextContent("會議改到週三 😀"));
    }

    [Fact]
    public async Task An_ollama_shaped_stream_ignores_reasoning_and_extra_fields_and_reports_the_trailing_usage()
    {
        // 本機伺服器常見的形狀：額外的欄位、思考內容放在 reasoning、每個區塊重送角色、用量在最後一個沒有選項的區塊
        const string Prefix = """{"id":"chatcmpl-42","object":"chat.completion.chunk","created":1733000000,"model":"qwen3:8b","system_fingerprint":"fp_ollama","choices":""";
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(
            Prefix + """[{"index":0,"delta":{"role":"assistant","content":"","reasoning":"The user wants a summary."},"finish_reason":null}]}""",
            Prefix + """[{"index":0,"delta":{"role":"assistant","content":"摘要："},"finish_reason":null}]}""",
            Prefix + """[{"index":0,"delta":{"role":"assistant","content":"週三開會"},"finish_reason":null}]}""",
            Prefix + """[{"index":0,"delta":{"role":"assistant","content":""},"finish_reason":"stop"}]}""",
            Prefix + """[],"usage":{"prompt_tokens":42,"completion_tokens":7,"total_tokens":49}}""",
            OpenAiPayloads.Done));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming | AiModelCapabilities.UsageReporting));

        Assert.Equal([new AiTextDelta("摘要："), new AiTextDelta("週三開會"), new AiUsageReported(new AiUsage(42, 7))], events[..^1]);
        AiResponseCompleted completed = Assert.IsType<AiResponseCompleted>(events[^1]);
        Assert.Equal(AiFinishReason.EndTurn, completed.Reason);
        Assert.Equal("qwen3:8b", completed.ResponseModel);
        Assert.Equal([new AiTextContent("摘要：週三開會")], completed.AssistantMessage.Content);
    }

    [Fact]
    public async Task An_ollama_shaped_tool_call_that_arrives_whole_in_one_chunk_is_reported()
    {
        const string Prefix = """{"id":"chatcmpl-43","object":"chat.completion.chunk","created":1733000000,"model":"qwen3:8b","system_fingerprint":"fp_ollama","choices":""";
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(
            Prefix + """[{"index":0,"delta":{"role":"assistant","content":"","tool_calls":[{"id":"call_x1","index":0,"type":"function","function":{"name":"search_mail","arguments":"{\"query\":\"is:unread\"}"}}]},"finish_reason":null}]}""",
            Prefix + """[{"index":0,"delta":{"role":"assistant","content":""},"finish_reason":"tool_calls"}]}""",
            OpenAiPayloads.Done));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming | AiModelCapabilities.ToolUse));

        Assert.Equal(new AiToolCallRequested("call_x1", "search_mail", "{\"query\":\"is:unread\"}"), events[0]);
        AiResponseCompleted completed = Assert.IsType<AiResponseCompleted>(events[1]);
        Assert.Equal(AiFinishReason.ToolUse, completed.Reason);
        Assert.Equal([new AiToolCallContent("call_x1", "search_mail", "{\"query\":\"is:unread\"}")], completed.AssistantMessage.Content);
    }

    [Theory]
    [InlineData("stop", AiFinishReason.EndTurn)]
    [InlineData("length", AiFinishReason.MaxTokens)]
    [InlineData("tool_calls", AiFinishReason.ToolUse)]
    [InlineData("function_call", AiFinishReason.ToolUse)]
    [InlineData("content_filter", AiFinishReason.ContentFilter)]
    [InlineData("something_new", AiFinishReason.Other)]
    public async Task Finish_reasons_map_to_the_contract(string reason, AiFinishReason expected)
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(OpenAiPayloads.Text("x"), OpenAiPayloads.Finish(reason), OpenAiPayloads.Done));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        OpenAiAdapterHarness.AssertCompleted(events[^1], expected, new AiTextContent("x"));
    }

    [Fact]
    public async Task A_response_without_usage_reports_no_usage_at_all()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(OpenAiPayloads.Text("OK"), OpenAiPayloads.Finish("stop"), OpenAiPayloads.Done));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming | AiModelCapabilities.UsageReporting));

        Assert.DoesNotContain(events, item => item is AiUsageReported);
    }

    [Fact]
    public async Task Usage_fields_that_are_missing_are_unknown_rather_than_zero()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(OpenAiPayloads.Text("OK"), OpenAiPayloads.Finish("stop"), OpenAiPayloads.Usage(40, null), OpenAiPayloads.Done));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming | AiModelCapabilities.UsageReporting));

        Assert.Equal(new AiUsageReported(new AiUsage(40, null)), Assert.Single(events, item => item is AiUsageReported));
    }

    [Fact]
    public async Task Empty_deltas_produce_no_events()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(
            OpenAiPayloads.Role(),
            OpenAiPayloads.Text(string.Empty),
            """{"choices":[{"index":0,"delta":{"content":null},"finish_reason":null}]}""",
            """{"choices":[]}""",
            OpenAiPayloads.Finish("stop"),
            OpenAiPayloads.Done));

        AiStreamEvent only = Assert.Single(await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming)));

        OpenAiAdapterHarness.AssertCompleted(only, AiFinishReason.EndTurn);
    }

    [Fact]
    public async Task Tool_call_deltas_are_accumulated_by_index_and_reported_when_the_finish_reason_arrives()
    {
        // 兩個工具的增量交錯，參數分散在多個區塊，中間夾著文字
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(
            OpenAiPayloads.Text("Let me look."),
            OpenAiPayloads.ToolCall(0, "call_a", "search_mail", string.Empty),
            OpenAiPayloads.ToolCall(1, "call_b", "get_thread", "{\"thr"),
            OpenAiPayloads.ToolCall(0, null, null, "{\"query\":"),
            OpenAiPayloads.ToolCall(1, null, null, "ead\":\"t:1\"}"),
            OpenAiPayloads.ToolCall(0, null, null, "\"from:a@example.com 會議\"}"),
            OpenAiPayloads.Finish("tool_calls"),
            OpenAiPayloads.Done));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming | AiModelCapabilities.ToolUse));

        var first = new AiToolCallContent("call_a", "search_mail", "{\"query\":\"from:a@example.com 會議\"}");
        var second = new AiToolCallContent("call_b", "get_thread", "{\"thread\":\"t:1\"}");
        Assert.Equal(
            [
                new AiTextDelta("Let me look."),
                new AiToolCallRequested(first.CallId, first.ToolName, first.ArgumentsJson),
                new AiToolCallRequested(second.CallId, second.ToolName, second.ArgumentsJson),
            ],
            events[..^1]);
        OpenAiAdapterHarness.AssertCompleted(events[^1], AiFinishReason.ToolUse, new AiTextContent("Let me look."), first, second);
    }

    [Fact]
    public async Task Tool_calls_without_an_index_are_told_apart_by_their_id()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(
            OpenAiPayloads.ToolCall(null, "call_a", "list_accounts", "{}"),
            OpenAiPayloads.ToolCall(null, "call_b", "search_mail", "{\"query\":"),
            OpenAiPayloads.ToolCall(null, null, null, "\"is:unread\"}"),
            OpenAiPayloads.Finish("tool_calls"),
            OpenAiPayloads.Done));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming | AiModelCapabilities.ToolUse));

        Assert.Equal(
            [
                new AiToolCallRequested("call_a", "list_accounts", "{}"),
                new AiToolCallRequested("call_b", "search_mail", "{\"query\":\"is:unread\"}"),
            ],
            events[..^1]);
    }

    [Fact]
    public async Task A_tool_call_without_id_or_arguments_gets_a_generated_id_and_an_empty_object()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(OpenAiPayloads.ToolCall(0, null, "list_accounts", null), OpenAiPayloads.Finish("tool_calls"), OpenAiPayloads.Done));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming | AiModelCapabilities.ToolUse));

        AiToolCallRequested call = Assert.IsType<AiToolCallRequested>(events[0]);
        Assert.StartsWith("call_", call.CallId, StringComparison.Ordinal);
        Assert.Equal("list_accounts", call.ToolName);
        Assert.Equal("{}", call.ArgumentsJson);
        OpenAiAdapterHarness.AssertCompleted(events[1], AiFinishReason.ToolUse, new AiToolCallContent(call.CallId, "list_accounts", "{}"));
    }

    [Fact]
    public async Task A_tool_call_without_a_name_is_an_invalid_response()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(OpenAiPayloads.ToolCall(0, "call_a", null, "{}"), OpenAiPayloads.Finish("tool_calls"), OpenAiPayloads.Done));

        (List<AiStreamEvent> events, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming | AiModelCapabilities.ToolUse));

        Assert.Empty(events);
        Assert.Equal(AiFailureKind.InvalidResponse, failure.Kind);
    }

    [Fact]
    public async Task Without_streaming_a_plain_request_produces_the_same_events_in_order()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.Json(OpenAiPayloads.Completion(
            "我先搜尋 😀",
            "tool_calls",
            [("call_a", "search_mail", "{\"query\":\"is:unread\"}"), ("call_b", "list_accounts", string.Empty)],
            usage: (30, 8))));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.ToolUse | AiModelCapabilities.UsageReporting));

        var first = new AiToolCallContent("call_a", "search_mail", "{\"query\":\"is:unread\"}");
        var second = new AiToolCallContent("call_b", "list_accounts", "{}");
        Assert.Equal(
            [
                new AiTextDelta("我先搜尋 😀"),
                new AiToolCallRequested(first.CallId, first.ToolName, first.ArgumentsJson),
                new AiToolCallRequested(second.CallId, second.ToolName, second.ArgumentsJson),
                new AiUsageReported(new AiUsage(30, 8)),
            ],
            events[..^1]);
        OpenAiAdapterHarness.AssertCompleted(events[^1], AiFinishReason.ToolUse, new AiTextContent("我先搜尋 😀"), first, second);
        Assert.False((bool?)Assert.Single(_harness.Server.Requests).Json["stream"]);
    }

    [Fact]
    public async Task Without_streaming_a_missing_finish_reason_completes_with_other()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.Json(OpenAiPayloads.Completion("partial", finishReason: null)));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.None));

        Assert.Equal(new AiTextDelta("partial"), events[0]);
        OpenAiAdapterHarness.AssertCompleted(events[1], AiFinishReason.Other, new AiTextContent("partial"));
    }

    [Fact]
    public async Task Without_streaming_a_response_without_choices_is_an_invalid_response()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.Json("""{"id":"x","choices":[]}"""));

        (_, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(AiModelCapabilities.None));

        Assert.Equal(AiFailureKind.InvalidResponse, failure.Kind);
    }

    [Fact]
    public async Task A_json_response_to_a_streaming_request_is_handled_as_a_complete_response()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.Json(OpenAiPayloads.Completion("OK", "stop")));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Equal(new AiTextDelta("OK"), events[0]);
        OpenAiAdapterHarness.AssertCompleted(events[1], AiFinishReason.EndTurn, new AiTextContent("OK"));
    }

    [Theory]
    [InlineData(FakeAiBodyFraming.Chunked)]
    [InlineData(FakeAiBodyFraming.ContentLength)]
    [InlineData(FakeAiBodyFraming.CloseDelimited)]
    public async Task Text_split_into_single_bytes_on_the_wire_is_reassembled_without_damage(FakeAiBodyFraming framing)
    {
        string[] pieces = ["會議改到", "週三 😀", "🎉 𠀀 café"];
        FakeAiResponse response = FakeAiResponse.EventStream(
            OpenAiPayloads.Text(pieces[0]),
            OpenAiPayloads.Text(pieces[1]),
            OpenAiPayloads.Text(pieces[2]),
            OpenAiPayloads.Finish("stop"),
            OpenAiPayloads.Done);
        _harness.Server.Enqueue(Path, response.SplitEvery(1) with { Framing = framing });

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Equal(pieces.Select(piece => (AiStreamEvent)new AiTextDelta(piece)), events[..^1]);
        OpenAiAdapterHarness.AssertCompleted(events[^1], AiFinishReason.EndTurn, new AiTextContent(string.Concat(pieces)));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public async Task Each_line_ending_style_is_accepted(string newline)
    {
        string stream = string.Concat(
            new[] { OpenAiPayloads.Text("a"), OpenAiPayloads.Text("b"), OpenAiPayloads.Finish("stop"), OpenAiPayloads.Done }
                .Select(data => $"data: {data}{newline}{newline}"));
        _harness.Server.Enqueue(Path, FakeAiResponse.RawEventStream(stream));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Equal([new AiTextDelta("a"), new AiTextDelta("b")], events[..^1]);
        OpenAiAdapterHarness.AssertCompleted(events[^1], AiFinishReason.EndTurn, new AiTextContent("ab"));
    }

    [Fact]
    public async Task Multi_line_data_comments_and_other_fields_are_handled_by_the_event_format()
    {
        // 一個 JSON 區塊分在兩行 data；註解、event 與 id 欄位都忽略
        string text = OpenAiPayloads.Text("joined");
        int middle = text.IndexOf("\"choices\"", StringComparison.Ordinal);
        string stream =
            ": keep-alive\n\n"
            + $"event: completion\nid: 1\ndata: {text[..middle]}\ndata: {text[middle..]}\n\n"
            + $"data: {OpenAiPayloads.Finish("stop")}\n: trailing comment\n\n"
            + "data: [DONE]\n\n";
        _harness.Server.Enqueue(Path, FakeAiResponse.RawEventStream(stream));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Equal(new AiTextDelta("joined"), events[0]);
        OpenAiAdapterHarness.AssertCompleted(events[1], AiFinishReason.EndTurn, new AiTextContent("joined"));
    }

    [Fact]
    public async Task Cancellation_ends_with_operation_canceled_and_no_completion_event()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeAiResponse first = FakeAiResponse.EventStream(OpenAiPayloads.Text("first"));
        FakeAiResponse rest = FakeAiResponse.EventStream(OpenAiPayloads.Finish("stop"), OpenAiPayloads.Done);
        _harness.Server.Enqueue(Path, first with
        {
            Segments = [.. first.Segments, .. rest.Segments.Select(segment => segment with { Gate = release.Task })],
        });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        List<AiStreamEvent> events = [];

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (AiStreamEvent item in _harness.Adapter.StreamAsync(
                _harness.Connection(),
                OpenAiAdapterHarness.Model(Streaming),
                OpenAiAdapterHarness.Request(),
                cancellation.Token))
            {
                events.Add(item);
                await cancellation.CancelAsync();
            }
        });

        Assert.Equal([new AiTextDelta("first")], events);
        release.SetResult();
    }

    [Fact]
    public async Task Cancellation_after_the_whole_response_arrived_still_produces_no_completion_event()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(OpenAiPayloads.Text("first"), OpenAiPayloads.Text("second"), OpenAiPayloads.Finish("stop"), OpenAiPayloads.Done));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        List<AiStreamEvent> events = [];

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (AiStreamEvent item in _harness.Adapter.StreamAsync(
                _harness.Connection(),
                OpenAiAdapterHarness.Model(Streaming),
                OpenAiAdapterHarness.Request(),
                cancellation.Token))
            {
                events.Add(item);
                await cancellation.CancelAsync();
            }
        });

        Assert.Equal([new AiTextDelta("first")], events);
    }

    [Theory]
    [InlineData(FakeAiBodyFraming.Chunked)]
    [InlineData(FakeAiBodyFraming.ContentLength)]
    [InlineData(FakeAiBodyFraming.CloseDelimited)]
    public async Task A_disconnect_before_the_finish_reason_fails_with_network_after_the_earlier_events(FakeAiBodyFraming framing)
    {
        FakeAiResponse response = FakeAiResponse.EventStream(OpenAiPayloads.Text("會議"), OpenAiPayloads.Text("改到週三"), OpenAiPayloads.Finish("stop"), OpenAiPayloads.Done);

        // 在第二個事件的中間、一個中文字的三個位元組之間切斷
        int cut = response.Body.AsSpan().IndexOf(Encoding.UTF8.GetBytes("到")) + 1;
        _harness.Server.Enqueue(Path, response with { Framing = framing, DisconnectAfterBytes = cut });

        (List<AiStreamEvent> events, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal([new AiTextDelta("會議")], events);
        Assert.Equal(AiFailureKind.Network, failure.Kind);
    }

    [Theory]
    [InlineData(FakeAiBodyFraming.Chunked)]
    [InlineData(FakeAiBodyFraming.ContentLength)]
    [InlineData(FakeAiBodyFraming.CloseDelimited)]
    public async Task A_connection_reset_before_the_finish_reason_fails_with_network_after_the_earlier_events(FakeAiBodyFraming framing)
    {
        // 重設可能丟棄用戶端還沒讀取的資料，所以等用戶端讀到第一個事件之後才放行重設
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeAiResponse response = FakeAiResponse.EventStream(OpenAiPayloads.Text("會議"), OpenAiPayloads.Text("改到週三"), OpenAiPayloads.Finish("stop"), OpenAiPayloads.Done);
        int cut = response.Body.AsSpan().IndexOf(Encoding.UTF8.GetBytes("到")) + 1;
        FakeAiResponse split = response.SplitAt(cut);
        _harness.Server.Enqueue(Path, split with
        {
            Segments = [split.Segments[0], split.Segments[1] with { Gate = release.Task }],
            Framing = framing,
            DisconnectAfterBytes = cut,
            ResetOnDisconnect = true,
        });

        (List<AiStreamEvent> events, AiModelException? failure) = await CollectReleasingAsync(_harness.Stream(Streaming), release, item => item is AiTextDelta);

        Assert.Equal([new AiTextDelta("會議")], events);
        Assert.Equal(AiFailureKind.Network, failure?.Kind);
    }

    [Fact]
    public async Task A_disconnect_after_tool_call_deltas_but_before_the_finish_reason_reports_no_tool_call()
    {
        FakeAiResponse response = FakeAiResponse.EventStream(
            OpenAiPayloads.ToolCall(0, "call_a", "archive_threads", "{\"threads\":[\"t:1\""),
            OpenAiPayloads.ToolCall(0, null, null, "]}"),
            OpenAiPayloads.Finish("tool_calls"),
            OpenAiPayloads.Done);
        int cut = FakeAiResponse.EventStream(OpenAiPayloads.ToolCall(0, "call_a", "archive_threads", "{\"threads\":[\"t:1\"")).Body.Length;
        _harness.Server.Enqueue(Path, response with { DisconnectAfterBytes = cut });

        (List<AiStreamEvent> events, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming | AiModelCapabilities.ToolUse));

        Assert.Empty(events);
        Assert.Equal(AiFailureKind.Network, failure.Kind);
    }

    [Theory]
    [InlineData(FakeAiBodyFraming.Chunked)]
    [InlineData(FakeAiBodyFraming.ContentLength)]
    [InlineData(FakeAiBodyFraming.CloseDelimited)]
    public async Task A_disconnect_after_the_finish_reason_but_before_done_completes_normally(FakeAiBodyFraming framing)
    {
        FakeAiResponse response = FakeAiResponse.EventStream(OpenAiPayloads.Text("完整"), OpenAiPayloads.Finish("length"), OpenAiPayloads.Usage(9, 2), OpenAiPayloads.Done);
        int cut = FakeAiResponse.EventStream(OpenAiPayloads.Text("完整"), OpenAiPayloads.Finish("length")).Body.Length;
        _harness.Server.Enqueue(Path, response with { Framing = framing, DisconnectAfterBytes = cut });

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming | AiModelCapabilities.UsageReporting));

        Assert.Equal(2, events.Count);
        Assert.Equal(new AiTextDelta("完整"), events[0]);
        OpenAiAdapterHarness.AssertCompleted(events[1], AiFinishReason.MaxTokens, new AiTextContent("完整"));
    }

    [Theory]
    [InlineData(FakeAiBodyFraming.Chunked)]
    [InlineData(FakeAiBodyFraming.ContentLength)]
    [InlineData(FakeAiBodyFraming.CloseDelimited)]
    public async Task A_connection_reset_after_the_finish_reason_completes_normally(FakeAiBodyFraming framing)
    {
        // 結束原因與最後一段文字在同一個區塊：用戶端讀到這段文字時已經收到結束原因，這時才放行重設
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string last = $$"""{"id":"chatcmpl-fake","object":"chat.completion.chunk","created":0,"model":"{{OpenAiPayloads.DefaultModel}}","choices":[{"index":0,"delta":{"content":"尾"},"finish_reason":"length"}]}""";
        FakeAiResponse head = FakeAiResponse.EventStream(OpenAiPayloads.Text("完整"), last);
        FakeAiResponse rest = FakeAiResponse.EventStream(OpenAiPayloads.Usage(9, 2), OpenAiPayloads.Done);
        _harness.Server.Enqueue(Path, head with
        {
            Segments = [.. head.Segments, .. rest.Segments.Select(segment => segment with { Gate = release.Task })],
            Framing = framing,
            DisconnectAfterBytes = head.Body.Length,
            ResetOnDisconnect = true,
        });

        (List<AiStreamEvent> events, AiModelException? failure) = await CollectReleasingAsync(
            _harness.Stream(Streaming | AiModelCapabilities.UsageReporting),
            release,
            item => item is AiTextDelta { Text: "尾" });

        Assert.Null(failure);
        Assert.Equal([new AiTextDelta("完整"), new AiTextDelta("尾")], events[..^1]);
        OpenAiAdapterHarness.AssertCompleted(events[^1], AiFinishReason.MaxTokens, new AiTextContent("完整尾"));
    }
    [Fact]
    public async Task Done_without_a_finish_reason_completes_with_other()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(OpenAiPayloads.Text("half"), OpenAiPayloads.Done));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Equal(new AiTextDelta("half"), events[0]);
        OpenAiAdapterHarness.AssertCompleted(events[1], AiFinishReason.Other, new AiTextContent("half"));
    }

    [Fact]
    public async Task Events_after_done_are_ignored()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(OpenAiPayloads.Text("kept"), OpenAiPayloads.Finish("stop"), OpenAiPayloads.Done, OpenAiPayloads.Text("ignored"), "not json"));

        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Equal(new AiTextDelta("kept"), events[0]);
        OpenAiAdapterHarness.AssertCompleted(events[1], AiFinishReason.EndTurn, new AiTextContent("kept"));
    }

    [Theory]
    [InlineData("""{"error":{"message":"overloaded right now","type":"server_error","code":null}}""", AiFailureKind.ServerError, "server_error")]
    [InlineData("""{"error":{"message":"slow down","type":"requests","code":"rate_limit_exceeded"}}""", AiFailureKind.RateLimited, "requests")]
    [InlineData("""{"error":{"message":"too long","type":"invalid_request_error","code":"context_length_exceeded"}}""", AiFailureKind.ContextTooLong, "invalid_request_error")]
    [InlineData("""{"error":{"message":"busy","code":503}}""", AiFailureKind.Overloaded, null)]
    [InlineData("""{"error":"model crashed"}""", AiFailureKind.ServerError, null)]
    [InlineData("""{"object":"error","message":"bad","type":"BadRequestError","code":400}""", AiFailureKind.InvalidRequest, "BadRequestError")]
    public async Task An_error_object_in_the_stream_fails_with_its_kind_after_the_earlier_events(string error, AiFailureKind kind, string? serverType)
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(OpenAiPayloads.Text("partial"), error, OpenAiPayloads.Finish("stop"), OpenAiPayloads.Done));

        (List<AiStreamEvent> events, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal([new AiTextDelta("partial")], events);
        Assert.Equal(kind, failure.Kind);
        Assert.Equal(serverType, failure.ServerErrorType);
        Assert.Null(failure.StatusCode);
        _harness.AssertNotLeaked(failure, "overloaded right now", "slow down", "too long", "busy", "model crashed", "partial");
    }

    [Theory]
    [InlineData("{\"choices\":[{\"index\":0,\"delta\":{\"content\":\"x\"}")]
    [InlineData("not json at all")]
    [InlineData("{\"choices\":[{\"index\":0,\"delta\":{\"content\":\"\\ud83d\"},\"finish_reason\":null}]}")]
    public async Task An_event_that_cannot_be_decoded_fails_with_invalid_response(string data)
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(OpenAiPayloads.Text("before"), data, OpenAiPayloads.Finish("stop"), OpenAiPayloads.Done));

        (List<AiStreamEvent> events, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal([new AiTextDelta("before")], events);
        Assert.Equal(AiFailureKind.InvalidResponse, failure.Kind);
        _harness.AssertNotLeaked(failure, "not json at all");
    }

    [Fact]
    public async Task Concurrent_calls_on_one_adapter_do_not_interfere()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(OpenAiPayloads.Text("one"), OpenAiPayloads.Finish("stop"), OpenAiPayloads.Done).SplitEvery(7));
        _harness.Server.Enqueue(Path, FakeAiResponse.EventStream(OpenAiPayloads.Text("one"), OpenAiPayloads.Finish("stop"), OpenAiPayloads.Done).SplitEvery(5));

        List<AiStreamEvent>[] results = await Task.WhenAll(
            OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming)),
            OpenAiAdapterHarness.CollectAsync(_harness.Stream(Streaming)));

        Assert.All(results, events => OpenAiAdapterHarness.AssertCompleted(events[^1], AiFinishReason.EndTurn, new AiTextContent("one")));
    }

    /// <summary>收集事件，在 <paramref name="releaseAfter"/> 成立的事件之後放行伺服器；傳回事件與擲出的失敗（正常結束時是 <see langword="null"/>）。</summary>
    private static async Task<(List<AiStreamEvent> Events, AiModelException? Failure)> CollectReleasingAsync(
        IAsyncEnumerable<AiStreamEvent> stream,
        TaskCompletionSource release,
        Func<AiStreamEvent, bool> releaseAfter)
    {
        List<AiStreamEvent> events = [];
        try
        {
            await foreach (AiStreamEvent item in stream)
            {
                events.Add(item);
                if (releaseAfter(item))
                {
                    release.TrySetResult();
                }
            }

            return (events, null);
        }
        catch (AiModelException failure)
        {
            return (events, failure);
        }
    }
}
