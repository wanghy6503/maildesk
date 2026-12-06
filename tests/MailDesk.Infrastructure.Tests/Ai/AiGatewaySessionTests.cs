using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Tests.Ai;

/// <summary>單次呼叫的工作階段（代理迴圈逐輪使用）、端點的描述、模型清單與連線測試。</summary>
public sealed class AiGatewaySessionTests : IDisposable
{
    private readonly AiGatewayFixture _fixture = new();

    private static CancellationToken Token => AiGatewayFixture.Token;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_session_streams_each_call_and_records_its_usage()
    {
        AiModelProfile profile = _fixture.AddLocalModel(capabilities: AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse | AiModelCapabilities.UsageReporting);
        _fixture.Adapter.Enqueue(
            FakeAiAdapter.Sequence(
                new AiToolCallRequested("c1", "search_mail", "{}"),
                new AiUsageReported(new AiUsage(100, 20)),
                new AiResponseCompleted(AiFinishReason.ToolUse, new AiMessage(AiRole.Assistant, [new AiToolCallContent("c1", "search_mail", "{}")]))),
            FakeAiAdapter.Reply("Found it.", new AiUsage(150, 10)));
        IAiCallSession session = await _fixture.Gateway.OpenSessionAsync(new AiSessionOptions { Action = AiAction.AskMailbox, RequiredCapabilities = AiModelCapabilities.ToolUse }, Token);
        AiModelRequest request = AiGatewayFixture.Request("Where is the invoice?") with { Tools = [new AiToolDefinition("search_mail", "Search.", "{}")] };

        List<AiStreamEvent> first = await CollectAsync(session.CallAsync(request, Token));
        List<AiStreamEvent> second = await CollectAsync(session.CallAsync(request, Token));

        Assert.IsType<AiToolCallRequested>(first[0]);
        Assert.Equal(AiFinishReason.ToolUse, Assert.IsType<AiResponseCompleted>(first[^1]).Reason);
        Assert.Equal("Found it.", Assert.IsType<AiTextDelta>(second[0]).Text);
        Assert.Equal(new AiUsageTotals(250, 30, null), session.Usage);
        Assert.Equal(profile.Id, session.Endpoint.Model);
        Assert.Equal(AiEffort.Medium, _fixture.Settings.Current.EffortFor(AiAction.AskMailbox));
        Assert.Equal(2L, _fixture.Scalar<long>("SELECT count(*) FROM ai_usage WHERE action = 'ask_mailbox' AND task_id IS NULL"));
    }

    [Fact]
    public async Task A_session_needs_the_declared_capabilities()
    {
        _fixture.AddLocalModel();

        AiGatewayException opening = await Assert.ThrowsAsync<AiGatewayException>(() =>
            _fixture.Gateway.OpenSessionAsync(new AiSessionOptions { Action = AiAction.AskMailbox, RequiredCapabilities = AiModelCapabilities.ToolUse }, Token));
        Assert.Equal(AiFailureReason.CapabilityMissing, opening.Failure.Reason);

        IAiCallSession session = await _fixture.Gateway.OpenSessionAsync(new AiSessionOptions { Action = AiAction.AskMailbox }, Token);
        AiGatewayException calling = await Assert.ThrowsAsync<AiGatewayException>(() =>
            CollectAsync(session.CallAsync(AiGatewayFixture.Request("x") with { Tools = [new AiToolDefinition("t", "d", "{}")] }, Token)));
        Assert.Equal(AiModelCapabilities.ToolUse, calling.Failure.MissingCapabilities);
        Assert.Empty(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task Without_configuration_a_session_cannot_be_opened()
    {
        AiGatewayException exception = await Assert.ThrowsAsync<AiGatewayException>(() =>
            _fixture.Gateway.OpenSessionAsync(new AiSessionOptions { Action = AiAction.NaturalLanguageSearch }, Token));

        Assert.Equal(AiFailureReason.NotConfigured, exception.Failure.Reason);
    }

    [Fact]
    public async Task A_session_asks_for_consent_once_even_when_every_send_must_be_confirmed()
    {
        AiModelProfile profile = _fixture.AddRemoteModel();
        _fixture.Settings.UpdateProvider(profile.Provider, "Remote", "https://api.example.com/v1", confirmEachSend: true);

        IAiCallSession session = await _fixture.Gateway.OpenSessionAsync(new AiSessionOptions { Action = AiAction.AskMailbox, Content = AiOutboundContent.MailboxData }, Token);
        await CollectAsync(session.CallAsync(AiGatewayFixture.Request("one"), Token));
        await CollectAsync(session.CallAsync(AiGatewayFixture.Request("two"), Token));

        AiConsentRequest request = Assert.Single(_fixture.Consent.Requests);
        Assert.Equal(AiOutboundContent.MailboxData, request.Content);
        Assert.Equal(2, _fixture.Adapter.Calls.Count);
        Assert.Equal(AiConsentState.EachSend, session.Endpoint.Consent);
    }

    [Fact]
    public async Task A_declined_session_fails_to_open_and_sends_nothing()
    {
        _fixture.AddRemoteModel();
        _fixture.Consent.Decision = AiConsentDecision.Cancel;

        AiGatewayException exception = await Assert.ThrowsAsync<AiGatewayException>(() =>
            _fixture.Gateway.OpenSessionAsync(new AiSessionOptions { Action = AiAction.AskMailbox }, Token));

        Assert.Equal(AiFailureReason.ConsentRequired, exception.Failure.Reason);
        Assert.Empty(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task An_error_after_output_is_thrown_after_the_events_and_says_there_was_output()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.FailAfter(FakeAiAdapter.Error(AiFailureKind.Network), new AiTextDelta("half")));
        IAiCallSession session = await _fixture.Gateway.OpenSessionAsync(new AiSessionOptions { Action = AiAction.AskMailbox }, Token);
        var received = new List<AiStreamEvent>();

        AiGatewayException exception = await Assert.ThrowsAsync<AiGatewayException>(async () =>
        {
            await foreach (AiStreamEvent streamEvent in session.CallAsync(AiGatewayFixture.Request("x"), Token))
            {
                received.Add(streamEvent);
            }
        });

        Assert.Equal("half", Assert.IsType<AiTextDelta>(Assert.Single(received)).Text);
        Assert.Equal(AiFailureReason.Network, exception.Failure.Reason);
        Assert.True(exception.HadOutput);
    }

    [Fact]
    public async Task A_stream_that_ends_without_the_end_event_after_output_just_ends()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Sequence(new AiTextDelta("half")));
        IAiCallSession session = await _fixture.Gateway.OpenSessionAsync(new AiSessionOptions { Action = AiAction.AskMailbox }, Token);

        List<AiStreamEvent> events = await CollectAsync(session.CallAsync(AiGatewayFixture.Request("x"), Token));

        Assert.Equal("half", Assert.IsType<AiTextDelta>(Assert.Single(events)).Text);
    }

    [Fact]
    public async Task The_usage_of_an_attempt_that_is_retried_does_not_appear_in_the_stream()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(
            FakeAiAdapter.FailAfter(FakeAiAdapter.Error(AiFailureKind.Overloaded, 529), new AiUsageReported(new AiUsage(99, null))),
            FakeAiAdapter.Reply("OK", new AiUsage(10, 5)));
        IAiCallSession session = await _fixture.Gateway.OpenSessionAsync(new AiSessionOptions { Action = AiAction.NaturalLanguageSearch }, Token);

        List<AiStreamEvent> events = await CollectAsync(session.CallAsync(AiGatewayFixture.Request("x"), Token));

        Assert.Equal(new AiUsage(10, 5), Assert.Single(events.OfType<AiUsageReported>()).Usage);
        Assert.Equal(2, _fixture.Adapter.Calls.Count);
        Assert.Equal(new AiUsageTotals(109, null, null), session.Usage);
    }

    [Fact]
    public async Task Cancelling_a_call_stops_it_and_records_the_usage()
    {
        _fixture.AddLocalModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Stall(new AiUsageReported(new AiUsage(7, null)), new AiTextDelta("par")));
        IAiCallSession session = await _fixture.Gateway.OpenSessionAsync(new AiSessionOptions { Action = AiAction.AskMailbox }, Token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (AiStreamEvent streamEvent in session.CallAsync(AiGatewayFixture.Request("x"), cancellation.Token))
            {
                if (streamEvent is AiTextDelta)
                {
                    await cancellation.CancelAsync();
                }
            }
        });

        Assert.Equal(7, session.Usage.InputTokens);
        Assert.Equal(7L, _fixture.Scalar<long>("SELECT input_tokens FROM ai_usage"));
    }

    [Fact]
    public void The_endpoint_description_shows_the_host_path_model_location_and_consent()
    {
        Assert.Null(_fixture.Gateway.DescribeEndpoint(AiAction.Summarize));
        AiModelProfile local = _fixture.AddLocalModel();
        AiProviderSettings claude = _fixture.Settings.AddProvider(AiProviderKind.Anthropic, "Claude", "https://api.anthropic.com", "sk-ant");
        AiModelProfile opus = _fixture.Settings.AddModel(new AiModelProfileDraft(
            claude.Id, "claude-opus-5-5", "Claude Opus 5.5", 1_000_000, 64_000, AiModelCapabilities.Streaming, SupportsEffort: true));

        AiEndpointDescription localDescription = _fixture.Gateway.DescribeEndpoint(AiAction.Summarize)!;
        AiEndpointDescription remote = _fixture.Gateway.DescribeEndpoint(AiAction.Summarize, opus.Id)!;

        Assert.Equal(("127.0.0.1", "/v1/chat/completions", true, AiConsentState.NotRequired, (AiEffort?)null), (localDescription.Host, localDescription.Path, localDescription.IsLocal, localDescription.Consent, localDescription.Effort));
        Assert.Equal(local.ModelId, localDescription.ModelId);
        Assert.Equal(("api.anthropic.com", "/v1/messages", false, AiConsentState.Required, (AiEffort?)AiEffort.Low), (remote.Host, remote.Path, remote.IsLocal, remote.Consent, remote.Effort));
        Assert.Equal(AiKeyState.Bound, remote.Key);
        Assert.Equal(("claude-opus-5-5", "Claude Opus 5.5", 1, 64_000), (remote.ModelId, remote.ModelDisplayName, remote.ModelVersion, remote.MaxOutputTokens));
    }

    [Fact]
    public async Task The_effort_is_sent_only_for_models_that_accept_it()
    {
        AiProviderSettings claude = _fixture.Settings.AddProvider(AiProviderKind.Anthropic, "Claude", "http://127.0.0.1:9000", null);
        AiModelProfile opus = _fixture.Settings.AddModel(new AiModelProfileDraft(
            claude.Id, "claude-opus-5-5", "Opus", 1_000_000, 100, AiModelCapabilities.Streaming, SupportsEffort: true, RefusalFallback: true));
        _fixture.Settings.SetDefaultModel(opus.Id);
        _fixture.Settings.SetAction(AiAction.Rewrite, model: null, AiEffort.High);

        await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(action: AiAction.Rewrite), Token)).Completion.WaitAsync(Token);
        await (await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(action: AiAction.Translate), Token)).Completion.WaitAsync(Token);

        Assert.Equal([AiEffort.High, AiEffort.Low], _fixture.Anthropic.Calls.Select(c => c.Model.Effort));
        Assert.All(_fixture.Anthropic.Calls, call => Assert.True(call.Model.RefusalFallback));
        Assert.Empty(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task The_connection_test_sends_the_fixed_text_without_asking_for_consent()
    {
        AiModelProfile profile = _fixture.AddRemoteModel();
        _fixture.Adapter.Enqueue(FakeAiAdapter.Reply("OK", new AiUsage(12, 1), responseModel: "model-remote-2026"));

        AiConnectionTestResult result = await _fixture.Gateway.TestConnectionAsync(profile.Id, Token);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Latency);
        Assert.Equal("model-remote-2026", result.ResponseModel);
        Assert.True(result.UsageReported);
        Assert.Equal(AiFinishReason.EndTurn, result.Finish);
        Assert.Null(result.Failure);
        Assert.Empty(_fixture.Consent.Requests);
        FakeCall call = Assert.Single(_fixture.Adapter.Calls);
        Assert.Equal("Reply with the single word OK.", ((AiTextContent)Assert.Single(call.Request.Messages).Content.Single()).Text);
        Assert.Empty(call.Request.Tools);
        Assert.Equal("sk-test-key", call.Connection.ApiKey!.Value);
        Assert.Equal(1L, _fixture.Scalar<long>("SELECT count(*) FROM ai_usage WHERE action = 'connection_test'"));
    }

    [Fact]
    public async Task A_failed_connection_test_reports_the_reason_without_throwing_and_is_not_retried()
    {
        AiModelProfile profile = _fixture.AddLocalModel();
        _fixture.Adapter.Default = FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.RateLimited, 429));

        AiConnectionTestResult result = await _fixture.Gateway.TestConnectionAsync(profile.Id, Token);
        AiConnectionTestResult missing = await _fixture.Gateway.TestConnectionAsync(new AiModelProfileId("missing"), Token);

        Assert.False(result.Succeeded);
        Assert.Equal(AiFailureReason.RateLimited, result.Failure!.Reason);
        Assert.False(result.UsageReported);
        Assert.Single(_fixture.Adapter.Calls);
        Assert.Equal(AiFailureReason.NotConfigured, missing.Failure!.Reason);
        Assert.Null(missing.Latency);
    }

    [Fact]
    public async Task Model_lists_go_through_the_gateway_and_respect_the_key_binding()
    {
        AiModelProfile profile = _fixture.AddRemoteModel();
        _fixture.Adapter.Models = (connection, _) => Task.FromResult(connection.ApiKey?.Value == "sk-test-key"
            ? new AiModelListResult(true, [new AiModelInfo("model-a", "Model A")])
            : AiModelListResult.NotSupported);

        AiModelListResult listed = await _fixture.Gateway.ListModelsAsync(profile.Provider, Token);
        Assert.Equal(["model-a"], listed.Models.Select(m => m.Id));

        _fixture.Settings.UpdateProvider(profile.Provider, "Remote", "https://other.example.net/v1", confirmEachSend: false);
        AiGatewayException blocked = await Assert.ThrowsAsync<AiGatewayException>(() => _fixture.Gateway.ListModelsAsync(profile.Provider, Token));

        Assert.Equal(AiFailureReason.KeyNotConfirmed, blocked.Failure.Reason);
        Assert.Equal(1, _fixture.Adapter.ModelListCalls);
        Assert.Empty(_fixture.Consent.Requests);
    }

    [Fact]
    public async Task Model_list_failures_are_mapped_and_an_unsupported_list_is_returned_as_is()
    {
        AiModelProfile profile = _fixture.AddLocalModel();
        _fixture.Adapter.Models = (_, _) => Task.FromResult(AiModelListResult.NotSupported);
        Assert.False((await _fixture.Gateway.ListModelsAsync(profile.Provider, Token)).Supported);

        _fixture.Adapter.Models = (_, _) => throw FakeAiAdapter.Error(AiFailureKind.Authentication, 401);
        Assert.Equal(AiFailureReason.Authentication, (await Assert.ThrowsAsync<AiGatewayException>(() => _fixture.Gateway.ListModelsAsync(profile.Provider, Token))).Failure.Reason);

        await Assert.ThrowsAsync<AiGatewayException>(() => _fixture.Gateway.ListModelsAsync(new AiProviderId("missing"), Token));
    }

    private static async Task<List<AiStreamEvent>> CollectAsync(IAsyncEnumerable<AiStreamEvent> events)
    {
        var list = new List<AiStreamEvent>();
        await foreach (AiStreamEvent streamEvent in events)
        {
            list.Add(streamEvent);
        }

        return list;
    }
}
