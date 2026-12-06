using System.Text;
using System.Text.Json.Nodes;
using MailDesk.Core.Ai;
using MailDesk.ProtocolTesting.Ai;
using static MailDesk.ProtocolTesting.Ai.AnthropicPayloads;

namespace MailDesk.Infrastructure.Tests.Ai.Providers.Anthropic;

/// <summary>Anthropic 配接器的串流：事件、結束原因、拒絕、用量、工具呼叫、切換模型、取消、斷線與錯誤事件。</summary>
public sealed class AnthropicStreamingTests : IAsyncDisposable
{
    private const string Path = FakeAnthropicServer.MessagesPath;
    private const AiModelCapabilities Streaming = AiModelCapabilities.Streaming;
    private const AiModelCapabilities StreamingTools = AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse;

    private readonly AnthropicAdapterHarness _harness = new();

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Fact]
    public async Task A_streamed_answer_produces_text_deltas_usage_and_a_completion_with_the_full_content()
    {
        _harness.Server.Enqueue(Path, Stream(
            MessageStart(usage: Usage(25, 1)),
            TextStart(0),
            TextDelta(0, "會議"),
            TextDelta(0, "改到週三"),
            BlockStop(0),
            MessageDelta("end_turn", Usage(null, 6)),
            MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Equal(5, events.Count);
        Assert.Equal(new AiUsageReported(new AiUsage(25, 1)), events[0]);
        Assert.Equal(new AiTextDelta("會議"), events[1]);
        Assert.Equal(new AiTextDelta("改到週三"), events[2]);
        Assert.Equal(new AiUsageReported(new AiUsage(25, 6)), events[3]);
        AiResponseCompleted completed = AnthropicAdapterHarness.AssertCompleted(events[4], AiFinishReason.EndTurn);
        Assert.Null(completed.RefusalCategory);
        Assert.Equal(new AiTextContent("會議改到週三"), completed.AssistantMessage.Content[0]);
        Assert.Equal(2, completed.AssistantMessage.Content.Count);
        AssertJsonEqual("""[{"type":"text","text":"會議改到週三"}]""", AnthropicAdapterHarness.Opaque(completed).Json);
    }

    [Theory]
    [InlineData("end_turn", AiFinishReason.EndTurn)]
    [InlineData("stop_sequence", AiFinishReason.EndTurn)]
    [InlineData("tool_use", AiFinishReason.ToolUse)]
    [InlineData("max_tokens", AiFinishReason.MaxTokens)]
    [InlineData("model_context_window_exceeded", AiFinishReason.MaxTokens)]
    [InlineData("refusal", AiFinishReason.Refusal)]
    [InlineData("pause_turn", AiFinishReason.Other)]
    [InlineData("compaction", AiFinishReason.Other)]
    [InlineData("a_reason_added_later", AiFinishReason.Other)]
    [InlineData(null, AiFinishReason.Other)]
    public async Task Stop_reasons_map_to_the_contract(string? stopReason, AiFinishReason expected)
    {
        _harness.Server.Enqueue(Path, Stream(MessageStart(), TextStart(0), TextDelta(0, "x"), BlockStop(0), MessageDelta(stopReason), MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        AnthropicAdapterHarness.AssertCompleted(events[^1], expected);
    }

    [Theory]
    [InlineData("cyber")]
    [InlineData("bio")]
    [InlineData("reasoning_extraction")]
    [InlineData("a_category_added_later")]
    public async Task A_refusal_reports_its_category(string category)
    {
        _harness.Server.Enqueue(Path, Stream(MessageStart(), MessageDelta("refusal", Usage(40, 0), category), MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        AiResponseCompleted completed = AnthropicAdapterHarness.AssertCompleted(events[^1], AiFinishReason.Refusal);
        Assert.Equal(category, completed.RefusalCategory);

        // 輸出之前就被拒絕：沒有任何內容可以放回對話
        Assert.Empty(completed.AssistantMessage.Content);
    }

    [Fact]
    public async Task A_refusal_without_a_category_completes_as_a_refusal_with_no_category()
    {
        _harness.Server.Enqueue(Path, Stream(MessageStart(), MessageDelta("refusal", withStopDetails: true), MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        AiResponseCompleted completed = AnthropicAdapterHarness.AssertCompleted(events[^1], AiFinishReason.Refusal);
        Assert.Null(completed.RefusalCategory);
    }

    [Fact]
    public async Task A_category_without_a_refusal_is_not_reported()
    {
        _harness.Server.Enqueue(Path, Stream(MessageStart(), TextStart(0), TextDelta(0, "fine"), BlockStop(0), MessageDelta("end_turn", refusalCategory: "cyber"), MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Null(AnthropicAdapterHarness.AssertCompleted(events[^1], AiFinishReason.EndTurn).RefusalCategory);
    }

    [Fact]
    public async Task A_refusal_midway_keeps_the_partial_text_in_the_completion()
    {
        _harness.Server.Enqueue(Path, Stream(MessageStart(), TextStart(0), TextDelta(0, "Partial"), BlockStop(0), MessageDelta("refusal", refusalCategory: "bio"), MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        AiResponseCompleted completed = AnthropicAdapterHarness.AssertCompleted(events[^1], AiFinishReason.Refusal);
        Assert.Equal("bio", completed.RefusalCategory);
        Assert.Equal(new AiTextContent("Partial"), completed.AssistantMessage.Content[0]);
    }

    [Fact]
    public async Task Input_tokens_include_the_cached_parts_which_are_also_reported_separately()
    {
        _harness.Server.Enqueue(Path, Stream(
            MessageStart(usage: Usage(input: 100, output: 1, cacheRead: 900, cacheWrite: 50)),
            TextStart(0),
            TextDelta(0, "x"),
            BlockStop(0),
            MessageDelta("end_turn", Usage(null, 42)),
            MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Equal(new AiUsageReported(new AiUsage(1050, 1, 900, 50)), events[0]);
        Assert.Equal(new AiUsageReported(new AiUsage(1050, 42, 900, 50)), events[^2]);
    }

    [Fact]
    public async Task Usage_in_the_message_delta_replaces_the_earlier_values()
    {
        _harness.Server.Enqueue(Path, Stream(
            MessageStart(usage: Usage(input: 10, output: 1, cacheRead: 0, cacheWrite: 0)),
            MessageDelta("end_turn", Usage(input: 12, output: 9, cacheRead: 3, cacheWrite: 4)),
            MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Equal(new AiUsageReported(new AiUsage(19, 9, 3, 4)), events[^2]);
    }

    [Fact]
    public async Task A_response_without_usage_reports_no_usage_at_all()
    {
        _harness.Server.Enqueue(Path, Stream(MessageStart(), TextStart(0), TextDelta(0, "x"), BlockStop(0), MessageDelta("end_turn"), MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming | AiModelCapabilities.UsageReporting));

        Assert.DoesNotContain(events, item => item is AiUsageReported);
        AnthropicAdapterHarness.AssertCompleted(events[^1], AiFinishReason.EndTurn);
    }

    [Fact]
    public async Task Usage_fields_that_are_missing_are_unknown_rather_than_zero()
    {
        _harness.Server.Enqueue(Path, Stream(MessageStart(), MessageDelta("end_turn", Usage(null, 7)), MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Equal(new AiUsageReported(new AiUsage(null, 7)), Assert.Single(events, item => item is AiUsageReported));
    }

    [Fact]
    public async Task Tool_call_arguments_split_across_many_deltas_are_reported_once_when_the_block_stops()
    {
        _harness.Server.Enqueue(Path, Stream(
            MessageStart(),
            TextStart(0),
            TextDelta(0, "Searching."),
            BlockStop(0),
            ToolUseStart(1, "toolu_01", "search_mail"),
            InputJsonDelta(1, ""),
            InputJsonDelta(1, "{\"que"),
            InputJsonDelta(1, "ry\": \"會議"),
            InputJsonDelta(1, "記錄\", \"limit\""),
            InputJsonDelta(1, ": 5}"),
            BlockStop(1),
            ToolUseStart(2, "toolu_02", "list_folders"),
            BlockStop(2),
            MessageDelta("tool_use", Usage(30, 20)),
            MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(StreamingTools));

        const string arguments = "{\"query\": \"會議記錄\", \"limit\": 5}";
        Assert.Equal(
            [
                new AiTextDelta("Searching."),
                new AiToolCallRequested("toolu_01", "search_mail", arguments),
                new AiToolCallRequested("toolu_02", "list_folders", "{}"),
                new AiUsageReported(new AiUsage(30, 20)),
            ],
            events[..^1]);
        AiResponseCompleted completed = AnthropicAdapterHarness.AssertCompleted(events[^1], AiFinishReason.ToolUse);
        Assert.Equal(
            [
                new AiTextContent("Searching."),
                new AiToolCallContent("toolu_01", "search_mail", arguments),
                new AiToolCallContent("toolu_02", "list_folders", "{}"),
            ],
            completed.AssistantMessage.Content.Take(3));
        AssertJsonEqual(
            """
            [
              {"type":"text","text":"Searching."},
              {"type":"tool_use","id":"toolu_01","name":"search_mail","input":{"query":"會議記錄","limit":5}},
              {"type":"tool_use","id":"toolu_02","name":"list_folders","input":{}}
            ]
            """,
            AnthropicAdapterHarness.Opaque(completed).Json);
    }

    [Fact]
    public async Task Tool_call_arguments_that_are_not_valid_json_are_passed_on_for_the_caller_to_reject()
    {
        _harness.Server.Enqueue(Path, Stream(
            MessageStart(),
            ToolUseStart(0, "toolu_01", "search_mail"),
            InputJsonDelta(0, "{\"query\": \"trunc"),
            BlockStop(0),
            MessageDelta("max_tokens"),
            MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(StreamingTools));

        Assert.Equal(new AiToolCallRequested("toolu_01", "search_mail", "{\"query\": \"trunc"), events[0]);
        AiResponseCompleted completed = AnthropicAdapterHarness.AssertCompleted(events[^1], AiFinishReason.MaxTokens);
        AssertJsonEqual("""[{"type":"tool_use","id":"toolu_01","name":"search_mail","input":{}}]""", AnthropicAdapterHarness.Opaque(completed).Json);
    }

    [Fact]
    public async Task A_tool_call_without_a_name_is_an_invalid_response()
    {
        _harness.Server.Enqueue(Path, Stream(MessageStart(), BlockStart(0, """{"type":"tool_use","id":"toolu_01","input":{}}"""), BlockStop(0), MessageDelta("tool_use"), MessageStop()));

        (List<AiStreamEvent> events, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(StreamingTools));

        Assert.Empty(events);
        Assert.Equal(AiFailureKind.InvalidResponse, failure.Kind);
    }

    [Fact]
    public async Task Thinking_is_kept_with_its_signature_for_the_next_turn_but_never_reported_as_text()
    {
        _harness.Server.Enqueue(Path, Stream(
            MessageStart(),
            ThinkingStart(0),
            ThinkingDelta(0, "Check the "),
            ThinkingDelta(0, "dates."),
            SignatureDelta(0, "c2lnbmF0dXJl+/=="),
            BlockStop(0),
            BlockStart(1, """{"type":"redacted_thinking","data":"b3BhcXVl"}"""),
            BlockStop(1),
            TextStart(2),
            TextDelta(2, "Wednesday."),
            BlockStop(2),
            MessageDelta("end_turn"),
            MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Equal([new AiTextDelta("Wednesday.")], events[..^1]);
        AiResponseCompleted completed = AnthropicAdapterHarness.AssertCompleted(events[^1], AiFinishReason.EndTurn);
        Assert.Equal(new AiTextContent("Wednesday."), completed.AssistantMessage.Content[0]);
        AssertJsonEqual(
            """
            [
              {"type":"thinking","thinking":"Check the dates.","signature":"c2lnbmF0dXJl+/=="},
              {"type":"redacted_thinking","data":"b3BhcXVl"},
              {"type":"text","text":"Wednesday."}
            ]
            """,
            AnthropicAdapterHarness.Opaque(completed).Json);
    }

    [Fact]
    public async Task A_fallback_before_any_output_reports_the_model_that_answered()
    {
        _harness.Server.Enqueue(Path, Stream(
            MessageStart(model: "claude-fallback-model"),
            FallbackStart(0, "claude-requested-model", "claude-fallback-model"),
            BlockStop(0),
            TextStart(1),
            TextDelta(1, "Answer."),
            BlockStop(1),
            MessageDelta("end_turn"),
            MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        AiResponseCompleted completed = AnthropicAdapterHarness.AssertCompleted(events[^1], AiFinishReason.EndTurn, "claude-fallback-model");
        AssertJsonEqual(
            """
            [
              {"type":"fallback","from":{"model":"claude-requested-model"},"to":{"model":"claude-fallback-model"}},
              {"type":"text","text":"Answer."}
            ]
            """,
            AnthropicAdapterHarness.Opaque(completed).Json);
    }

    [Fact]
    public async Task After_a_fallback_midway_only_text_from_before_the_switch_is_kept_for_the_next_turn()
    {
        _harness.Server.Enqueue(Path, Stream(
            MessageStart(model: "claude-requested-model"),
            ThinkingStart(0),
            ThinkingDelta(0, "declined model thinking"),
            SignatureDelta(0, "c2ln"),
            BlockStop(0),
            TextStart(1),
            TextDelta(1, "Partial "),
            BlockStop(1),
            ToolUseStart(2, "toolu_declined", "search_mail"),
            BlockStop(2),
            FallbackStart(3, "claude-requested-model", "claude-fallback-model"),
            BlockStop(3),
            ThinkingStart(4),
            ThinkingDelta(4, "fallback thinking"),
            SignatureDelta(4, "ZmFsbGJhY2s="),
            BlockStop(4),
            TextStart(5),
            TextDelta(5, "answer."),
            BlockStop(5),
            MessageDelta("end_turn"),
            MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(StreamingTools));

        AiResponseCompleted completed = AnthropicAdapterHarness.AssertCompleted(events[^1], AiFinishReason.EndTurn, "claude-fallback-model");
        Assert.Equal(new AiTextContent("Partial answer."), completed.AssistantMessage.Content[0]);
        Assert.DoesNotContain(completed.AssistantMessage.Content, content => content is AiToolCallContent);
        AssertJsonEqual(
            """
            [
              {"type":"text","text":"Partial "},
              {"type":"fallback","from":{"model":"claude-requested-model"},"to":{"model":"claude-fallback-model"}},
              {"type":"thinking","thinking":"fallback thinking","signature":"ZmFsbGJhY2s="},
              {"type":"text","text":"answer."}
            ]
            """,
            AnthropicAdapterHarness.Opaque(completed).Json);
    }

    [Theory]
    [InlineData(FakeAiBodyFraming.Chunked)]
    [InlineData(FakeAiBodyFraming.ContentLength)]
    [InlineData(FakeAiBodyFraming.CloseDelimited)]
    public async Task Text_split_into_single_bytes_on_the_wire_is_reassembled_without_damage(FakeAiBodyFraming framing)
    {
        FakeAiResponse response = Stream(MessageStart(), TextStart(0), TextDelta(0, "週三下午 😀 é"), BlockStop(0), MessageDelta("end_turn"), MessageStop());
        _harness.Server.Enqueue(Path, response.SplitEvery(1) with { Framing = framing });

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Equal(new AiTextDelta("週三下午 😀 é"), events[0]);
        AnthropicAdapterHarness.AssertCompleted(events[^1], AiFinishReason.EndTurn);
    }

    [Fact]
    public async Task Ping_and_unknown_events_are_ignored()
    {
        _harness.Server.Enqueue(Path, Stream(
            Ping(),
            MessageStart(),
            Ping(),
            Event("a_future_event", """{"type":"a_future_event","value":1}"""),
            TextStart(0),
            Delta(0, """{"type":"a_future_delta","value":1}"""),
            TextDelta(0, "kept"),
            BlockStop(0),
            MessageDelta("end_turn"),
            MessageStop()));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Equal(new AiTextDelta("kept"), events[0]);
        AnthropicAdapterHarness.AssertCompleted(events[1], AiFinishReason.EndTurn);
    }

    [Fact]
    public async Task Nothing_after_the_message_stop_is_read()
    {
        _harness.Server.Enqueue(Path, Stream(
            MessageStart(),
            TextStart(0),
            TextDelta(0, "kept"),
            BlockStop(0),
            MessageDelta("end_turn"),
            MessageStop(),
            TextDelta(0, "ignored"),
            "data: not json\n\n"));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming));

        Assert.Equal(2, events.Count);
        Assert.Equal(new AiTextDelta("kept"), events[0]);
        AnthropicAdapterHarness.AssertCompleted(events[1], AiFinishReason.EndTurn);
    }

    [Fact]
    public async Task Cancellation_ends_with_operation_canceled_and_no_completion_event()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeAiResponse first = Stream(MessageStart(), TextStart(0), TextDelta(0, "first"));
        FakeAiResponse rest = Stream(BlockStop(0), MessageDelta("end_turn"), MessageStop());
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
                AnthropicAdapterHarness.Model(Streaming),
                AnthropicAdapterHarness.Request(),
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
        _harness.Server.Enqueue(Path, Stream(MessageStart(), TextStart(0), TextDelta(0, "first"), TextDelta(0, "second"), BlockStop(0), MessageDelta("end_turn"), MessageStop()));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        List<AiStreamEvent> events = [];

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (AiStreamEvent item in _harness.Adapter.StreamAsync(
                _harness.Connection(),
                AnthropicAdapterHarness.Model(Streaming),
                AnthropicAdapterHarness.Request(),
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
    public async Task A_disconnect_in_the_middle_of_an_event_fails_with_network_after_the_earlier_events(FakeAiBodyFraming framing)
    {
        FakeAiResponse response = Stream(MessageStart(), TextStart(0), TextDelta(0, "會議"), TextDelta(0, "改到週三"), BlockStop(0), MessageDelta("end_turn"), MessageStop());

        // 在第二個文字增量的中間、一個中文字的三個位元組之間切斷
        int cut = response.Body.AsSpan().IndexOf(Encoding.UTF8.GetBytes("到")) + 1;
        _harness.Server.Enqueue(Path, response with { Framing = framing, DisconnectAfterBytes = cut });

        (List<AiStreamEvent> events, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal([new AiTextDelta("會議")], events);
        Assert.Equal(AiFailureKind.Network, failure.Kind);
    }

    [Theory]
    [InlineData(FakeAiBodyFraming.Chunked)]
    [InlineData(FakeAiBodyFraming.ContentLength)]
    [InlineData(FakeAiBodyFraming.CloseDelimited)]
    public async Task A_disconnect_after_the_stop_reason_but_before_the_message_stop_produces_no_completion(FakeAiBodyFraming framing)
    {
        FakeAiResponse response = Stream(MessageStart(), TextStart(0), TextDelta(0, "完整"), BlockStop(0), MessageDelta("end_turn", Usage(9, 2)), MessageStop());
        int cut = Stream(MessageStart(), TextStart(0), TextDelta(0, "完整"), BlockStop(0), MessageDelta("end_turn", Usage(9, 2))).Body.Length;
        _harness.Server.Enqueue(Path, response with { Framing = framing, DisconnectAfterBytes = cut });

        (List<AiStreamEvent> events, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal([new AiTextDelta("完整"), new AiUsageReported(new AiUsage(9, 2))], events);
        Assert.Equal(AiFailureKind.Network, failure.Kind);
    }

    [Theory]
    [InlineData(FakeAiBodyFraming.Chunked)]
    [InlineData(FakeAiBodyFraming.ContentLength)]
    [InlineData(FakeAiBodyFraming.CloseDelimited)]
    public async Task A_connection_reset_before_the_message_stop_fails_with_network_after_the_earlier_events(FakeAiBodyFraming framing)
    {
        // 重設可能丟棄用戶端還沒讀取的資料，所以等用戶端讀到文字之後才放行重設
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeAiResponse head = Stream(MessageStart(), TextStart(0), TextDelta(0, "會議"));
        FakeAiResponse rest = Stream(TextDelta(0, "改到週三"), BlockStop(0), MessageDelta("end_turn"), MessageStop());
        _harness.Server.Enqueue(Path, head with
        {
            Segments = [.. head.Segments, .. rest.Segments.Select(segment => segment with { Gate = release.Task })],
            Framing = framing,
            DisconnectAfterBytes = head.Body.Length,
            ResetOnDisconnect = true,
        });

        (List<AiStreamEvent> events, AiModelException? failure) = await CollectReleasingAsync(_harness.Stream(Streaming), release, item => item is AiTextDelta);

        Assert.Equal([new AiTextDelta("會議")], events);
        Assert.Equal(AiFailureKind.Network, failure?.Kind);
    }

    [Fact]
    public async Task A_disconnect_after_tool_call_deltas_but_before_the_block_stops_reports_no_tool_call()
    {
        FakeAiResponse response = Stream(
            MessageStart(),
            ToolUseStart(0, "toolu_01", "archive_threads"),
            InputJsonDelta(0, "{\"threads\":[\"t:1\""),
            InputJsonDelta(0, "]}"),
            BlockStop(0),
            MessageDelta("tool_use"),
            MessageStop());
        int cut = Stream(MessageStart(), ToolUseStart(0, "toolu_01", "archive_threads"), InputJsonDelta(0, "{\"threads\":[\"t:1\"")).Body.Length;
        _harness.Server.Enqueue(Path, response with { DisconnectAfterBytes = cut });

        (List<AiStreamEvent> events, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(StreamingTools));

        Assert.Empty(events);
        Assert.Equal(AiFailureKind.Network, failure.Kind);
    }

    [Theory]
    [InlineData("overloaded_error", AiFailureKind.Overloaded)]
    [InlineData("rate_limit_error", AiFailureKind.RateLimited)]
    [InlineData("api_error", AiFailureKind.ServerError)]
    [InlineData("invalid_request_error", AiFailureKind.InvalidRequest)]
    [InlineData("an_error_added_later", AiFailureKind.ServerError)]
    public async Task An_error_event_in_the_stream_fails_with_its_kind_after_the_earlier_events(string type, AiFailureKind kind)
    {
        _harness.Server.Enqueue(Path, Stream(
            MessageStart(),
            TextStart(0),
            TextDelta(0, "partial"),
            ErrorEvent(type, "Overloaded for owner@example.com"),
            BlockStop(0),
            MessageDelta("end_turn"),
            MessageStop()));

        (List<AiStreamEvent> events, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal([new AiTextDelta("partial")], events);
        Assert.Equal(kind, failure.Kind);
        Assert.Equal(type, failure.ServerErrorType);
        Assert.Null(failure.StatusCode);
        _harness.AssertNotLeaked(failure, "owner@example.com", "partial");
    }

    [Theory]
    [InlineData("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"\ud83d"}}""")]
    [InlineData("content_block_delta", """{"type":"content_block_delta","index":7,"delta":{"type":"text_delta","text":"orphan"}}""")]
    [InlineData("content_block_delta", """{"type":"content_block_delta","delta":{"type":"text_delta","text":"no index"}}""")]
    [InlineData("content_block_start", """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""")]
    [InlineData("content_block_start", """{"type":"content_block_start","index":1}""")]
    public async Task An_event_that_cannot_be_interpreted_fails_with_invalid_response(string name, string data)
    {
        _harness.Server.Enqueue(Path, Stream(
            MessageStart(),
            TextStart(0),
            TextDelta(0, "before"),
            Event(name, data),
            BlockStop(0),
            MessageDelta("end_turn"),
            MessageStop()));

        (List<AiStreamEvent> events, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal([new AiTextDelta("before")], events);
        Assert.Equal(AiFailureKind.InvalidResponse, failure.Kind);
        _harness.AssertNotLeaked(failure, "orphan");
    }

    [Fact]
    public async Task Without_streaming_a_plain_request_produces_the_same_events_in_order()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.Json(Message(
            "tool_use",
            [TextBlock("會議改到週三。"), ToolUseBlock("toolu_01", "search_mail", """{"query":"週三"}""")],
            Usage(input: 20, output: 15, cacheRead: 5, cacheWrite: 0))));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.ToolUse));

        Assert.Equal(
            [
                new AiTextDelta("會議改到週三。"),
                new AiToolCallRequested("toolu_01", "search_mail", """{"query":"週三"}"""),
                new AiUsageReported(new AiUsage(25, 15, 5, 0)),
            ],
            events[..^1]);
        AiResponseCompleted completed = AnthropicAdapterHarness.AssertCompleted(events[^1], AiFinishReason.ToolUse);
        AssertJsonEqual(
            """[{"type":"text","text":"會議改到週三。"},{"type":"tool_use","id":"toolu_01","name":"search_mail","input":{"query":"週三"}}]""",
            AnthropicAdapterHarness.Opaque(completed).Json);
        JsonObject body = Assert.Single(_harness.Server.Requests).Json;
        Assert.False(body.ContainsKey("stream") && (bool?)body["stream"] == true);
    }

    [Fact]
    public async Task Without_streaming_a_refusal_reports_its_category_and_no_usage_when_none_is_given()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.Json(Message("refusal", [], refusalCategory: "cyber")));

        List<AiStreamEvent> events = await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.None));

        AiResponseCompleted completed = AnthropicAdapterHarness.AssertCompleted(Assert.Single(events), AiFinishReason.Refusal);
        Assert.Equal("cyber", completed.RefusalCategory);
    }

    [Fact]
    public async Task Without_streaming_an_error_object_in_a_successful_response_fails_with_its_kind()
    {
        _harness.Server.Enqueue(Path, FakeAiResponse.Json(Error("overloaded_error", "Busy for owner@example.com")));

        (_, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(AiModelCapabilities.None));

        Assert.Equal(AiFailureKind.Overloaded, failure.Kind);
        Assert.Equal("overloaded_error", failure.ServerErrorType);
        _harness.AssertNotLeaked(failure, "owner@example.com");
    }

    [Fact]
    public async Task Concurrent_calls_on_one_adapter_do_not_interfere()
    {
        _harness.Server.Enqueue(Path, Stream(MessageStart(), TextStart(0), TextDelta(0, "one"), BlockStop(0), MessageDelta("end_turn"), MessageStop()).SplitEvery(7));
        _harness.Server.Enqueue(Path, Stream(MessageStart(), TextStart(0), TextDelta(0, "one"), BlockStop(0), MessageDelta("end_turn"), MessageStop()).SplitEvery(5));

        List<AiStreamEvent>[] results = await Task.WhenAll(
            AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming)),
            AnthropicAdapterHarness.CollectAsync(_harness.Stream(Streaming)));

        Assert.All(results, events => Assert.Equal(new AiTextContent("one"), AnthropicAdapterHarness.AssertCompleted(events[^1], AiFinishReason.EndTurn).AssistantMessage.Content[0]));
    }

    private static void AssertJsonEqual(string expected, string actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual)), $"Expected {expected} but got {actual}.");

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
        finally
        {
            release.TrySetResult();
        }
    }
}
