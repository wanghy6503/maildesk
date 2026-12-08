using MailDesk.Core.Ai;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Tests.Ai;

/// <summary>任務的狀態、結果與每一種未完整與失敗的原因。</summary>
public sealed class AiGatewayTaskTests : IDisposable
{
    private readonly AiGatewayFixture _fixture = new();

    private static CancellationToken Token => AiGatewayFixture.Token;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_task_moves_from_queued_to_running_to_completed_and_records_its_usage()
    {
        AiModelProfile profile = _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply("Two points.", new AiUsage(40, 7)));
        var states = new List<AiTaskState>();

        IAiTask task = await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token);
        task.Changed += (_, snapshot) =>
        {
            lock (states)
            {
                states.Add(snapshot.State);
            }
        };
        AiTaskSnapshot final = await task.Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Completed, final.State);
        Assert.Equal("Two points.", final.Text);
        Assert.Empty(final.Failures);
        Assert.Empty(final.Gaps);
        Assert.Equal(new AiUsageTotals(40, 7, null), final.Usage);
        Assert.Equal(new AiTaskModel(profile.Id, 1, profile.ModelId, profile.DisplayName, "served-model"), final.Model);
        Assert.NotNull(final.StartedAt);
        // 變更通知可能在完成的工作之後才送達，也可能在訂閱之前就送出了一部分：等到最後一則是完成（或根本沒有收到通知），
        // 再檢查收到的順序沒有從執行中退回排隊中
        Assert.True(
            SpinWait.SpinUntil(() => { lock (states) { return states.Count == 0 || states[^1] == AiTaskState.Completed; } }, TimeSpan.FromSeconds(5)),
            "The last change notification was not the completed state.");
        lock (states)
        {
            Assert.DoesNotContain(AiTaskState.Queued, states.SkipWhile(s => s != AiTaskState.Running));
        }

        Assert.Equal("completed", _fixture.Scalar<string>("SELECT state FROM ai_task WHERE id = @id", new { id = task.Id.Value }));
        Assert.Equal(1L, _fixture.Scalar<long>("SELECT count(*) FROM ai_usage WHERE task_id = @id AND action = 'summarize' AND input_tokens = 40 AND output_tokens = 7 AND finish_reason = 'end_turn'", new { id = task.Id.Value }));

        FakeCall call = Assert.Single(_fixture.Adapter.Calls);
        Assert.Equal(profile.ModelId, call.Model.ModelId);
        Assert.Equal(100, call.Model.MaxOutputTokens);
        Assert.Null(call.Model.Effort);
        Assert.Null(call.Connection.ApiKey);
        Assert.Equal("http://127.0.0.1:11434/v1", call.Connection.BaseAddress.ToString().TrimEnd('/'));
    }

    [Fact]
    public async Task Without_a_configured_model_the_task_fails_while_queued_and_sends_nothing()
    {
        IAiTask task = await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token);
        AiTaskSnapshot final = await task.Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Failed, final.State);
        Assert.Equal(AiFailureReason.NotConfigured, Assert.Single(final.Failures).Reason);
        Assert.Null(final.StartedAt);
        Assert.Null(final.Model);
        Assert.Empty(_fixture.Adapter.Calls);
        Assert.Equal("failed", _fixture.Scalar<string>("SELECT state FROM ai_task WHERE id = @id", new { id = task.Id.Value }));
    }

    [Fact]
    public async Task A_missing_capability_fails_the_task_before_anything_is_sent()
    {
        _fixture.AddLocalModel(capabilities: AiModelCapabilities.Streaming);
        AiTaskDefinition definition = AiGatewayFixture.Definition() with { RequiredCapabilities = AiModelCapabilities.StructuredOutput };

        AiTaskSnapshot final = await (await _fixture.Gateway.StartTaskAsync(definition, Token)).Completion.WaitAsync(Token);

        AiFailure failure = Assert.Single(final.Failures);
        Assert.Equal(AiFailureReason.CapabilityMissing, failure.Reason);
        Assert.Equal(AiModelCapabilities.StructuredOutput, failure.MissingCapabilities);
        Assert.Empty(_fixture.Adapter.Calls);
    }

    public static TheoryData<string, AiTaskState, AiGapKind?, AiFailureReason?, string?> SingleSegmentOutcomes() => new()
    {
        // 行為、狀態、缺口、失敗的原因、拒絕的類別
        { "end_turn", AiTaskState.Completed, null, null, null },
        { "tool_use", AiTaskState.Completed, null, null, null },
        { "max_tokens", AiTaskState.Incomplete, AiGapKind.OutputTruncated, null, null },
        { "other", AiTaskState.Incomplete, AiGapKind.UnknownFinish, null, null },
        { "no_end", AiTaskState.Incomplete, AiGapKind.Interrupted, null, null },
        { "error_after_output", AiTaskState.Incomplete, AiGapKind.Interrupted, null, null },
        { "refusal", AiTaskState.Failed, null, AiFailureReason.Refusal, "cyber" },
        { "content_filter", AiTaskState.Failed, null, AiFailureReason.Refusal, AiFailure.ContentFilterCategory },
        { "empty_stream", AiTaskState.Failed, null, AiFailureReason.InvalidResponse, null },
    };

    [Theory]
    [MemberData(nameof(SingleSegmentOutcomes))]
    public async Task Each_way_a_response_ends_maps_to_a_state_and_a_reason(string behavior, AiTaskState state, AiGapKind? gap, AiFailureReason? failure, string? category)
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(behavior switch
        {
            "end_turn" => FakeAiAdapter.Reply("done"),
            "tool_use" => FakeAiAdapter.Reply("done", reason: AiFinishReason.ToolUse),
            "max_tokens" => FakeAiAdapter.Reply("cut", reason: AiFinishReason.MaxTokens),
            "other" => FakeAiAdapter.Reply("odd", reason: AiFinishReason.Other),
            "no_end" => FakeAiAdapter.Sequence(new AiTextDelta("partial"), new AiUsageReported(new AiUsage(3, 1))),
            "error_after_output" => FakeAiAdapter.FailAfter(FakeAiAdapter.Error(AiFailureKind.Network), new AiTextDelta("partial")),
            "refusal" => FakeAiAdapter.Reply(string.Empty, reason: AiFinishReason.Refusal, refusalCategory: "cyber"),
            "content_filter" => FakeAiAdapter.Reply("x", reason: AiFinishReason.ContentFilter),
            _ => FakeAiAdapter.Sequence(),
        });

        AiTaskSnapshot final = await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token)).Completion.WaitAsync(Token);

        Assert.Equal(state, final.State);
        Assert.Equal(gap, final.Gaps.SingleOrDefault()?.Kind);
        Assert.Equal(failure, final.Failures.SingleOrDefault()?.Reason);
        Assert.Equal(category, final.Failures.SingleOrDefault()?.RefusalCategory);
        if (gap is { } kind)
        {
            Assert.Equal("m1", final.Gaps[0].Segment);
        }

        if (behavior == "error_after_output")
        {
            Assert.Equal(AiFailureReason.Network, final.Gaps[0].Failure!.Reason);
            Assert.Equal("partial", final.Text);
        }

        if (behavior == "no_end")
        {
            Assert.Null(final.Gaps[0].Failure);
        }

        Assert.Single(_fixture.Adapter.Calls);
        Assert.Equal(
            AiCodesOf(state),
            _fixture.Scalar<string>("SELECT state FROM ai_task WHERE id = @id", new { id = final.Id.Value }));
    }

    public static TheoryData<AiFailureKind, int?, AiFailureReason> ErrorsBeforeOutput() => new()
    {
        { AiFailureKind.Authentication, 401, AiFailureReason.Authentication },
        { AiFailureKind.PermissionDenied, 403, AiFailureReason.PermissionDenied },
        { AiFailureKind.InvalidRequest, 400, AiFailureReason.InvalidRequest },
        { AiFailureKind.ModelNotFound, 404, AiFailureReason.ModelNotFound },
        { AiFailureKind.ContextTooLong, 413, AiFailureReason.ContextTooLong },
        { AiFailureKind.ServerError, 500, AiFailureReason.ServerError },
        { AiFailureKind.Network, null, AiFailureReason.Network },
        { AiFailureKind.InvalidResponse, null, AiFailureReason.InvalidResponse },
    };

    [Theory]
    [MemberData(nameof(ErrorsBeforeOutput))]
    public async Task Errors_before_any_output_fail_the_task_with_the_matching_reason_and_are_not_retried(AiFailureKind kind, int? status, AiFailureReason reason)
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Fail(FakeAiAdapter.Error(kind, status, serverType: "some_error")));

        AiTaskSnapshot final = await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token)).Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Failed, final.State);
        AiFailure failure = Assert.Single(final.Failures);
        Assert.Equal(reason, failure.Reason);
        Assert.Equal(status, failure.StatusCode);
        Assert.Equal("some_error", failure.ServerErrorType);
        Assert.NotNull(final.StartedAt);
        Assert.Single(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task A_redirect_fails_with_the_target_origin()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Fail(new AiModelException(AiFailureKind.Redirected, "Redirected.") { StatusCode = 302, RedirectOrigin = "https://other.example.net" }));

        AiTaskSnapshot final = await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token)).Completion.WaitAsync(Token);

        AiFailure failure = Assert.Single(final.Failures);
        Assert.Equal(AiFailureReason.Redirected, failure.Reason);
        Assert.Equal("https://other.example.net", failure.RedirectOrigin);
    }

    [Fact]
    public async Task One_failed_segment_with_others_succeeding_is_incomplete_and_all_failing_is_failed()
    {
        _fixture.AddLocalModel();
        AiTaskDefinition definition = AiGatewayFixture.Definition() with
        {
            Segments =
            [
                new AiTaskSegment("m1", AiGatewayFixture.Request("one")),
                new AiTaskSegment("m2", AiGatewayFixture.Request("two")),
            ],
        };
        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply("first"), FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.ServerError, 500)));

        AiTaskSnapshot partial = await (await _fixture.Gateway.StartTaskAsync(definition, Token)).Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Incomplete, partial.State);
        AiTaskGap gap = Assert.Single(partial.Gaps);
        Assert.Equal(AiGapKind.SegmentFailed, gap.Kind);
        Assert.Equal("m2", gap.Segment);
        Assert.Equal(AiFailureReason.ServerError, gap.Failure!.Reason);
        Assert.Equal("first", partial.Text);
        Assert.Equal([AiSegmentState.Done, AiSegmentState.Failed], partial.Segments.Select(s => s.State));

        _fixture.Adapter.Enqueue(FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.ServerError, 500)), FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.Network)));
        AiTaskSnapshot failed = await (await _fixture.Gateway.StartTaskAsync(definition, Token)).Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Failed, failed.State);
        Assert.Equal([AiFailureReason.ServerError, AiFailureReason.Network], failed.Failures.Select(f => f.Reason));
    }

    [Fact]
    public async Task Segments_without_a_combine_step_are_joined_in_order()
    {
        _fixture.AddLocalModel();
        AiTaskDefinition definition = AiGatewayFixture.Definition(action: AiAction.Translate) with
        {
            Segments = [new AiTaskSegment("p1", AiGatewayFixture.Request("one")), new AiTaskSegment("p2", AiGatewayFixture.Request("two"))],
        };
        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply("Uno."), FakeAiAdapter.Reply("Dos."));

        AiTaskSnapshot final = await (await _fixture.Gateway.StartTaskAsync(definition, Token)).Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Completed, final.State);
        Assert.Equal("Uno.\n\nDos.", final.Text);
        Assert.Equal(new AiUsageTotals(20, 10, null), final.Usage);
    }

    [Fact]
    public async Task The_combine_step_receives_every_segment_result_and_its_output_is_the_result()
    {
        _fixture.AddLocalModel();
        IReadOnlyList<AiSegmentResult>? received = null;
        AiTaskDefinition definition = AiGatewayFixture.Definition() with
        {
            Segments = [new AiTaskSegment("m1", AiGatewayFixture.Request("one")), new AiTaskSegment("m2", AiGatewayFixture.Request("two"))],
            Combine = results =>
            {
                received = results;
                return new AiCombineRequest(AiGatewayFixture.Request("combine " + string.Join("|", results.Select(r => r.Text))));
            },
        };
        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply("A"), FakeAiAdapter.Reply("B", reason: AiFinishReason.MaxTokens), FakeAiAdapter.Reply("Summary"));

        AiTaskSnapshot final = await (await _fixture.Gateway.StartTaskAsync(definition, Token)).Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Incomplete, final.State);
        Assert.Equal("Summary", final.Text);
        Assert.Equal(AiGapKind.OutputTruncated, Assert.Single(final.Gaps).Kind);
        Assert.Equal("m2", final.Gaps[0].Segment);
        Assert.Equal([("m1", "A", true), ("m2", "B", false)], received!.Select(r => (r.Id, r.Text, r.Succeeded)));
        Assert.Equal("combine A|B", ((AiTextContent)_fixture.Adapter.Calls[2].Request.Messages[0].Content[0]).Text);
    }

    [Fact]
    public async Task A_failing_combine_step_or_a_throwing_combine_function_fails_the_task()
    {
        _fixture.AddLocalModel();
        AiTaskDefinition definition = AiGatewayFixture.Definition() with
        {
            Combine = _ => new AiCombineRequest(AiGatewayFixture.Request("combine")),
        };
        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply("A"), FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.ServerError, 500)));

        AiTaskSnapshot failedCombine = await (await _fixture.Gateway.StartTaskAsync(definition, Token)).Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Failed, failedCombine.State);
        Assert.Equal(AiFailureReason.ServerError, Assert.Single(failedCombine.Failures).Reason);

        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply("A"));
        AiTaskSnapshot throwing = await (await _fixture.Gateway.StartTaskAsync(
            definition with { Combine = _ => throw new FormatException("bad segment output") },
            Token)).Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Failed, throwing.State);
        Assert.Equal(AiFailureReason.InvalidResponse, Assert.Single(throwing.Failures).Reason);
    }

    [Fact]
    public async Task An_invalid_output_is_retried_once_with_the_error_and_a_second_invalid_output_fails()
    {
        _fixture.AddLocalModel();
        AiTaskDefinition definition = AiGatewayFixture.Definition() with
        {
            Segments = [new AiTaskSegment("m1", AiGatewayFixture.Request("json please"), output => output.StartsWith('{') ? null : "Output must be a JSON object.")],
        };
        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply("not json"), FakeAiAdapter.Reply("{\"ok\":true}"));

        AiTaskSnapshot fixedOnRetry = await (await _fixture.Gateway.StartTaskAsync(definition, Token)).Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Completed, fixedOnRetry.State);
        Assert.Equal("{\"ok\":true}", fixedOnRetry.Text);
        AiModelRequest retry = _fixture.Adapter.Calls[1].Request;
        Assert.Equal(3, retry.Messages.Count);
        Assert.Equal(AiRole.Assistant, retry.Messages[1].Role);
        Assert.Contains("Output must be a JSON object.", ((AiTextContent)retry.Messages[2].Content[0]).Text, StringComparison.Ordinal);
        Assert.Equal(new AiUsageTotals(20, 10, null), fixedOnRetry.Usage);

        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply("still not"), FakeAiAdapter.Reply("nope"));
        AiTaskSnapshot invalid = await (await _fixture.Gateway.StartTaskAsync(definition, Token)).Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Failed, invalid.State);
        Assert.Equal(AiFailureReason.InvalidResponse, Assert.Single(invalid.Failures).Reason);
        Assert.Equal(4, _fixture.Adapter.Calls.Count);
    }

    [Fact]
    public async Task Gaps_declared_by_the_caller_make_an_otherwise_complete_result_incomplete()
    {
        _fixture.AddLocalModel();
        var missing = new AiSourceGap(AiSourceGapKind.MissingBody, [new MessageId(7)]);

        AiTaskSnapshot final = await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition() with { SourceGaps = [missing] }, Token))
            .Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Incomplete, final.State);
        AiTaskGap gap = Assert.Single(final.Gaps);
        Assert.Equal(AiGapKind.SourceGap, gap.Kind);
        Assert.Same(missing, gap.Source);
    }

    [Fact]
    public async Task New_mail_reported_while_running_makes_the_result_incomplete()
    {
        _fixture.AddLocalModel();
        var gate = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Gated(gate, started));

        IAiTask task = await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token);
        await started.Task.WaitAsync(Token);
        task.ReportSourceChanged();
        gate.SetResult();
        AiTaskSnapshot final = await task.Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Incomplete, final.State);
        Assert.Equal(AiGapKind.SourceChanged, Assert.Single(final.Gaps).Kind);
    }

    [Fact]
    public async Task Cancelling_a_running_task_stops_it_and_keeps_the_usage_already_reported()
    {
        _fixture.AddLocalModel(inputPrice: 1m, outputPrice: 2m);
        _fixture.Adapter.Enqueue(FakeAiAdapter.Stall(new AiUsageReported(new AiUsage(50, null)), new AiTextDelta("par")));
        IAiTask task = await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token);
        await WaitUntilAsync(() => task.Current.Text == "par");

        task.Cancel();
        AiTaskSnapshot final = await task.Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Cancelled, final.State);
        Assert.Equal(AiCancelReason.User, final.CancelReason);
        Assert.Equal("par", final.Text);
        Assert.Equal(50, final.Usage.InputTokens);
        Assert.Null(final.Usage.OutputTokens);
        Assert.Null(final.Usage.CostUsd);
        (long? input, long? output, long? cost) = _fixture.Query<(long?, long?, long?)>("SELECT input_tokens, output_tokens, cost_nanousd FROM ai_usage").Single();
        Assert.Equal(50, input);
        Assert.Null(output);
        Assert.Null(cost);
        Assert.Equal("cancelled", _fixture.Scalar<string>("SELECT state FROM ai_task WHERE id = @id", new { id = task.Id.Value }));
        task.Cancel();
    }

    [Fact]
    public async Task Invalid_definitions_are_rejected_before_a_task_is_created()
    {
        _fixture.AddLocalModel();
        AiTaskDefinition valid = AiGatewayFixture.Definition();

        await Assert.ThrowsAsync<ArgumentException>(() => _fixture.Gateway.StartTaskAsync(valid with { Segments = [] }, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => _fixture.Gateway.StartTaskAsync(valid with { PromptVersion = " " }, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => _fixture.Gateway.StartTaskAsync(
            valid with { Segments = [new AiTaskSegment("a", AiGatewayFixture.Request("x")), new AiTaskSegment("a", AiGatewayFixture.Request("y"))] },
            Token));
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT count(*) FROM ai_task"));
    }

    [Fact]
    public async Task A_task_for_an_account_that_no_longer_exists_still_runs_and_is_recorded_without_the_account()
    {
        _fixture.AddLocalModel();

        AiTaskSnapshot final = await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition() with { Account = new AccountId(42) }, Token))
            .Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Completed, final.State);
        Assert.Null(_fixture.Scalar<long?>("SELECT account_id FROM ai_task WHERE id = @id", new { id = final.Id.Value }));
    }

    [Fact]
    public async Task The_frozen_task_row_has_identifiers_and_hashes_but_no_text()
    {
        _fixture.AddLocalModel();
        AiTaskDefinition definition = AiGatewayFixture.Definition("Secret body text <email id=\"m1\">confidential</email>") with
        {
            Source = AiTaskSource.FromMessages([new AiSourceMessage(new MessageId(5), "hash-5")]),
            OutputOptions = "lang=en",
        };

        AiTaskSnapshot final = await (await _fixture.Gateway.StartTaskAsync(definition, Token)).Completion.WaitAsync(Token);

        string frozen = _fixture.Scalar<string>("SELECT frozen FROM ai_task WHERE id = @id", new { id = final.Id.Value });
        Assert.Contains("hash-5", frozen, StringComparison.Ordinal);
        Assert.Contains("summarize/1", frozen, StringComparison.Ordinal);
        Assert.Contains("lang=en", frozen, StringComparison.Ordinal);
        Assert.DoesNotContain("confidential", frozen, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret body", frozen, StringComparison.Ordinal);
    }

    internal static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the condition.");
            await Task.Delay(10, Token);
        }
    }

    private static string AiCodesOf(AiTaskState state) => state.ToString().ToLowerInvariant();
}
