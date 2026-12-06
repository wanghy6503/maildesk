using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Tests.Ai;

/// <summary>
/// 外傳的同意與金鑰的綁定：遠端第一次詢問、端點來源或金鑰改變後再詢問、每次確認、本機不需要；
/// 拒絕時配接器沒有收到任何請求；端點的來源改變之後舊的金鑰不再送出。
/// </summary>
public sealed class AiGatewayConsentTests : IDisposable
{
    private const string Address = "https://api.example.com/v1";
    private const string OtherAddress = "https://other.example.net/v1";

    private readonly AiGatewayFixture _fixture = new();

    private static CancellationToken Token => AiGatewayFixture.Token;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task The_first_remote_run_asks_once_and_the_allowed_consent_is_remembered()
    {
        AiModelProfile profile = _fixture.AddRemoteModel(Address);
        AiTaskDefinition definition = AiGatewayFixture.Definition() with { Content = AiOutboundContent.MessageText | AiOutboundContent.Selection };

        AiTaskSnapshot first = await RunAsync(definition);
        AiTaskSnapshot second = await RunAsync(definition);

        Assert.Equal(AiTaskState.Completed, first.State);
        Assert.Equal(AiTaskState.Completed, second.State);
        AiConsentRequest request = Assert.Single(_fixture.Consent.Requests);
        Assert.Equal(
            new AiConsentRequest(profile.Provider, "Remote", "api.example.com", profile.ModelId, profile.DisplayName, AiAction.Summarize, definition.Content, EachSend: false),
            request);
        AiProviderSettings provider = _fixture.Settings.Current.FindProvider(profile.Provider)!;
        Assert.True(provider.HasValidConsent);
        Assert.Equal(new AiConsentRecord("https://api.example.com", provider.ApiKey, AiGatewayFixture.Start), provider.Consent);
        Assert.All(_fixture.Adapter.Calls, call => Assert.Equal("sk-test-key", call.Connection.ApiKey!.Value));
    }

    [Fact]
    public async Task Declining_fails_the_task_while_queued_and_sends_nothing()
    {
        AiModelProfile profile = _fixture.AddRemoteModel(Address);
        _fixture.Consent.Decision = AiConsentDecision.Cancel;

        AiTaskSnapshot final = await RunAsync();

        Assert.Equal(AiTaskState.Failed, final.State);
        Assert.Equal(AiFailureReason.ConsentRequired, Assert.Single(final.Failures).Reason);
        Assert.Null(final.StartedAt);
        Assert.Empty(_fixture.Adapter.Calls);
        Assert.Null(_fixture.Settings.Current.FindProvider(profile.Provider)!.Consent);
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT count(*) FROM ai_usage"));
    }

    [Fact]
    public async Task Without_a_consent_interface_every_remote_run_is_declined()
    {
        _fixture.AddRemoteModel(Address);
        _fixture.Prompt = DenyingAiConsentPrompt.Instance;

        AiTaskSnapshot final = await RunAsync();

        Assert.Equal(AiFailureReason.ConsentRequired, Assert.Single(final.Failures).Reason);
        Assert.Empty(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task A_prompt_that_throws_counts_as_declined()
    {
        _fixture.AddRemoteModel(Address);
        _fixture.Prompt = new ThrowingPrompt();

        AiTaskSnapshot final = await RunAsync();

        Assert.Equal(AiFailureReason.ConsentRequired, Assert.Single(final.Failures).Reason);
        Assert.Empty(_fixture.Adapter.Calls);
    }

    [Fact]
    public async Task After_the_origin_changes_the_old_key_is_not_sent_until_confirmed_and_consent_is_asked_again()
    {
        AiModelProfile profile = _fixture.AddRemoteModel(Address);
        await RunAsync();
        _fixture.Settings.UpdateProvider(profile.Provider, "Remote", OtherAddress, confirmEachSend: false);

        AiTaskSnapshot blocked = await RunAsync();

        Assert.Equal(AiFailureReason.KeyNotConfirmed, Assert.Single(blocked.Failures).Reason);
        Assert.Single(_fixture.Adapter.Calls);
        Assert.Single(_fixture.Consent.Requests);

        _fixture.Settings.ConfirmKeyForEndpoint(profile.Provider);
        AiTaskSnapshot confirmed = await RunAsync();

        Assert.Equal(AiTaskState.Completed, confirmed.State);
        Assert.Equal(2, _fixture.Consent.Requests.Count);
        Assert.Equal("other.example.net", _fixture.Consent.Requests[1].Host);
        FakeCall moved = _fixture.Adapter.Calls[1];
        Assert.Equal(OtherAddress, moved.Connection.BaseAddress.ToString());
        Assert.Equal("sk-test-key", moved.Connection.ApiKey!.Value);
    }

    [Fact]
    public async Task A_key_entered_after_the_origin_changes_is_the_only_key_sent_to_the_new_origin()
    {
        AiModelProfile profile = _fixture.AddRemoteModel(Address);
        await RunAsync();
        _fixture.Settings.UpdateProvider(profile.Provider, "Remote", OtherAddress, confirmEachSend: false);
        await RunAsync();

        _fixture.Settings.SetApiKey(profile.Provider, "sk-other-key");
        AiTaskSnapshot final = await RunAsync();

        Assert.Equal(AiTaskState.Completed, final.State);
        Assert.Equal(2, _fixture.Consent.Requests.Count);
        Assert.Equal(
            [(Address, "sk-test-key"), (OtherAddress, "sk-other-key")],
            _fixture.Adapter.Calls.Select(c => (c.Connection.BaseAddress.ToString(), c.Connection.ApiKey!.Value)));
    }

    [Fact]
    public async Task A_new_key_for_the_same_origin_asks_for_consent_again()
    {
        AiModelProfile profile = _fixture.AddRemoteModel(Address);
        await RunAsync();

        _fixture.Settings.SetApiKey(profile.Provider, "sk-rotated");
        await RunAsync();

        Assert.Equal(2, _fixture.Consent.Requests.Count);
        Assert.Equal("sk-rotated", _fixture.Adapter.Calls[1].Connection.ApiKey!.Value);
    }

    [Fact]
    public async Task Confirm_each_send_asks_before_every_run()
    {
        AiModelProfile profile = _fixture.AddRemoteModel(Address);
        _fixture.Settings.UpdateProvider(profile.Provider, "Remote", Address, confirmEachSend: true);

        await RunAsync();
        await RunAsync();
        _fixture.Consent.Decision = AiConsentDecision.Cancel;
        AiTaskSnapshot declined = await RunAsync();

        Assert.Equal(3, _fixture.Consent.Requests.Count);
        Assert.All(_fixture.Consent.Requests, request => Assert.True(request.EachSend));
        Assert.Equal(AiFailureReason.ConsentRequired, Assert.Single(declined.Failures).Reason);
        Assert.Equal(2, _fixture.Adapter.Calls.Count);
    }

    [Fact]
    public async Task A_local_endpoint_never_asks()
    {
        AiModelProfile profile = _fixture.AddLocalModel();
        _fixture.Settings.UpdateProvider(profile.Provider, "Local", "http://127.0.0.1:11434/v1", confirmEachSend: true);
        _fixture.Prompt = DenyingAiConsentPrompt.Instance;

        Assert.Equal(AiTaskState.Completed, (await RunAsync()).State);
        Assert.Empty(_fixture.Consent.Requests);
    }

    [Fact]
    public async Task Tasks_starting_together_share_one_question()
    {
        _fixture.AddRemoteModel(Address);
        _fixture.Consent.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        IAiTask first = await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token);
        IAiTask second = await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token);
        await AiGatewayTaskTests.WaitUntilAsync(() => _fixture.Consent.Requests.Count == 1);
        _fixture.Consent.Gate.SetResult();
        AiTaskSnapshot[] finals = await Task.WhenAll(first.Completion, second.Completion).WaitAsync(Token);

        Assert.All(finals, final => Assert.Equal(AiTaskState.Completed, final.State));
        Assert.Single(_fixture.Consent.Requests);
    }

    [Fact]
    public async Task Revoking_the_saved_consent_stops_the_remaining_segments()
    {
        AiModelProfile profile = _fixture.AddRemoteModel(Address);
        _fixture.Settings.GrantConsent(profile.Provider);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fixture.Adapter.Enqueue(FakeAiAdapter.Gated(gate, started));
        AiTaskDefinition definition = AiGatewayFixture.Definition() with
        {
            Segments = [new AiTaskSegment("m1", AiGatewayFixture.Request("one")), new AiTaskSegment("m2", AiGatewayFixture.Request("two"))],
        };

        IAiTask task = await _fixture.Gateway.StartTaskAsync(definition, Token);
        await started.Task.WaitAsync(Token);
        _fixture.Settings.RevokeConsent(profile.Provider);
        gate.SetResult();
        AiTaskSnapshot final = await task.Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Incomplete, final.State);
        AiTaskGap gap = Assert.Single(final.Gaps);
        Assert.Equal(("m2", AiFailureReason.ConsentRequired), (gap.Segment, gap.Failure!.Reason));
        Assert.Single(_fixture.Adapter.Calls);
        Assert.Empty(_fixture.Consent.Requests);
    }

    [Fact]
    public async Task A_key_changed_while_the_question_is_open_is_not_covered_by_the_answer()
    {
        AiModelProfile profile = _fixture.AddRemoteModel(Address);
        _fixture.Consent.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        IAiTask task = await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token);
        await AiGatewayTaskTests.WaitUntilAsync(() => _fixture.Consent.Requests.Count == 1);
        _fixture.Settings.SetApiKey(profile.Provider, "sk-swapped");
        _fixture.Consent.Gate.SetResult();
        AiTaskSnapshot final = await task.Completion.WaitAsync(Token);

        Assert.Equal(AiFailureReason.ConsentRequired, Assert.Single(final.Failures).Reason);
        Assert.Empty(_fixture.Adapter.Calls);
        Assert.Null(_fixture.Settings.Current.FindProvider(profile.Provider)!.Consent);
    }

    [Fact]
    public async Task Cancelling_while_the_question_is_open_cancels_the_task()
    {
        _fixture.AddRemoteModel(Address);
        _fixture.Consent.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        IAiTask task = await _fixture.Gateway.StartTaskAsync(AiGatewayFixture.Definition(), Token);
        await AiGatewayTaskTests.WaitUntilAsync(() => _fixture.Consent.Requests.Count == 1);
        task.Cancel();
        AiTaskSnapshot final = await task.Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Cancelled, final.State);
        Assert.Empty(_fixture.Adapter.Calls);
    }

    private Task<AiTaskSnapshot> RunAsync() => RunAsync(AiGatewayFixture.Definition());

    private async Task<AiTaskSnapshot> RunAsync(AiTaskDefinition definition) =>
        await (await _fixture.Gateway.StartTaskAsync(definition, Token)).Completion.WaitAsync(Token);

    private sealed class ThrowingPrompt : IAiConsentPrompt
    {
        public Task<AiConsentDecision> RequestAsync(AiConsentRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The prompt window could not be shown.");
    }
}
