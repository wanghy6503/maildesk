using System.Globalization;
using System.Net;
using System.Net.Sockets;
using MailDesk.Core.Ai;
using MailDesk.Infrastructure.Ai.Providers.Anthropic;
using MailDesk.Infrastructure.Tests.SampleData;
using MailDesk.ProtocolTesting.Ai;
using Microsoft.Extensions.DependencyInjection;
using static MailDesk.ProtocolTesting.Ai.AnthropicPayloads;

namespace MailDesk.Infrastructure.Tests.Ai.Providers.Anthropic;

/// <summary>Anthropic 配接器的失敗：HTTP 狀態、<c>retry-after</c>、SDK 不重試、轉址不跟隨、連線失敗、模型清單與註冊。</summary>
public sealed class AnthropicFailureTests : IAsyncDisposable
{
    private const AiModelCapabilities Streaming = AiModelCapabilities.Streaming;
    private const string MessagesPath = FakeAnthropicServer.MessagesPath;
    private const string ModelsPath = FakeAnthropicServer.ModelsPath;

    // 錯誤本文中的說明文字：不得出現在例外與日誌中
    private const string ServerMessage = "Account sk-leaky owner@example.com exceeded the quota";

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly AnthropicAdapterHarness _harness = new(new FixedTimeProvider(Now, TimeZoneInfo.Utc));

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Theory]
    [InlineData(400, "invalid_request_error", AiFailureKind.InvalidRequest)]
    [InlineData(401, "authentication_error", AiFailureKind.Authentication)]
    [InlineData(402, "billing_error", AiFailureKind.InvalidRequest)]
    [InlineData(403, "permission_error", AiFailureKind.PermissionDenied)]
    [InlineData(404, "not_found_error", AiFailureKind.ModelNotFound)]
    [InlineData(408, "timeout_error", AiFailureKind.InvalidRequest)]
    [InlineData(409, "conflict_error", AiFailureKind.InvalidRequest)]
    [InlineData(413, "request_too_large", AiFailureKind.ContextTooLong)]
    [InlineData(422, "invalid_request_error", AiFailureKind.InvalidRequest)]
    [InlineData(429, "rate_limit_error", AiFailureKind.RateLimited)]
    [InlineData(500, "api_error", AiFailureKind.ServerError)]
    [InlineData(502, "api_error", AiFailureKind.ServerError)]
    [InlineData(503, "overloaded_error", AiFailureKind.Overloaded)]
    [InlineData(504, "timeout_error", AiFailureKind.ServerError)]
    [InlineData(529, "overloaded_error", AiFailureKind.Overloaded)]
    public async Task An_http_error_maps_to_its_kind_with_the_server_error_type_and_no_events(int status, string type, AiFailureKind kind)
    {
        _harness.Server.Enqueue(MessagesPath, ErrorResponse(status, type, ServerMessage));

        (List<AiStreamEvent> events, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Empty(events);
        Assert.Equal(kind, failure.Kind);
        Assert.Equal(status, failure.StatusCode);
        Assert.Equal(type, failure.ServerErrorType);
        Assert.Null(failure.RetryAfter);
        Assert.Null(failure.RedirectOrigin);
        _harness.AssertNotLeaked(failure, ServerMessage, "sk-leaky", "owner@example.com");
    }

    [Theory]
    [InlineData(400, AiFailureKind.InvalidRequest)]
    [InlineData(401, AiFailureKind.Authentication)]
    [InlineData(429, AiFailureKind.RateLimited)]
    [InlineData(529, AiFailureKind.Overloaded)]
    public async Task Without_streaming_an_http_error_maps_the_same_way(int status, AiFailureKind kind)
    {
        _harness.Server.Enqueue(MessagesPath, ErrorResponse(status, "some_error_type", ServerMessage));

        (_, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(AiModelCapabilities.None));

        Assert.Equal(kind, failure.Kind);
        Assert.Equal(status, failure.StatusCode);
        Assert.Equal("some_error_type", failure.ServerErrorType);
        _harness.AssertNotLeaked(failure, ServerMessage);
    }

    [Theory]
    [InlineData("""{"type":"error","error":{"type":"type with spaces","message":"x"}}""")]
    [InlineData("""{"type":"error","error":{"type":"配額不足","message":"x"}}""")]
    [InlineData("""{"error":"model 'claude-test-model' not found"}""")]
    [InlineData("<html><body>Bad gateway</body></html>")]
    [InlineData("")]
    public async Task An_error_body_without_a_code_like_type_still_maps_by_status(string body)
    {
        _harness.Server.Enqueue(MessagesPath, FakeAiResponse.Json(body, 404) with { ContentType = "text/plain" });

        (_, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal(AiFailureKind.ModelNotFound, failure.Kind);
        Assert.Null(failure.ServerErrorType);
        _harness.AssertNotLeaked(failure, "type with spaces", "配額不足", "Bad gateway", "claude-test-model");
    }

    [Theory]
    [InlineData(429, AiFailureKind.RateLimited)]
    [InlineData(503, AiFailureKind.Overloaded)]
    [InlineData(529, AiFailureKind.Overloaded)]
    public async Task Retry_after_in_seconds_is_reported(int status, AiFailureKind kind)
    {
        _harness.Server.Enqueue(MessagesPath, ErrorResponse(status, "rate_limit_error") with { Headers = [("Retry-After", "7")] });

        (_, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal(kind, failure.Kind);
        Assert.Equal(TimeSpan.FromSeconds(7), failure.RetryAfter);
    }

    [Fact]
    public async Task Retry_after_as_an_http_date_is_measured_from_the_injected_clock()
    {
        string date = Now.AddSeconds(30).ToString("R", CultureInfo.InvariantCulture);
        _harness.Server.Enqueue(MessagesPath, ErrorResponse(529, "overloaded_error") with { Headers = [("Retry-After", date)] });

        (_, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal(TimeSpan.FromSeconds(30), failure.RetryAfter);
    }

    [Theory]
    [InlineData(408)]
    [InlineData(409)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(529)]
    public async Task The_sdk_does_not_retry_even_when_the_server_asks_it_to(int status)
    {
        // 第二個回應只有在 SDK 自行重試時才會被用到
        _harness.Server.Enqueue(MessagesPath, ErrorResponse(status, "rate_limit_error") with { Headers = [("Retry-After", "0"), ("x-should-retry", "true")] });
        _harness.Server.Enqueue(MessagesPath, Stream(MessageStart(), MessageDelta("end_turn"), MessageStop()));

        await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Single(_harness.Server.Requests);
    }

    [Fact]
    public async Task Without_streaming_the_sdk_does_not_retry_either()
    {
        _harness.Server.Enqueue(MessagesPath, ErrorResponse(429, "rate_limit_error") with { Headers = [("Retry-After", "0"), ("x-should-retry", "true")] });
        _harness.Server.Enqueue(MessagesPath, FakeAiResponse.Json(Message("end_turn", [TextBlock("retried")])));

        (_, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(AiModelCapabilities.None));

        Assert.Equal(AiFailureKind.RateLimited, failure.Kind);
        Assert.Single(_harness.Server.Requests);
    }

    [Fact]
    public async Task A_failed_connection_is_not_retried_either()
    {
        _harness.Server.Enqueue(MessagesPath, Stream(MessageStart()) with { DisconnectAfterBytes = 0, ResetOnDisconnect = true });
        _harness.Server.Enqueue(MessagesPath, Stream(MessageStart(), MessageDelta("end_turn"), MessageStop()));

        (_, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal(AiFailureKind.Network, failure.Kind);
        Assert.Single(_harness.Server.Requests);
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task A_redirect_is_not_followed_and_the_target_receives_nothing(int status)
    {
        await using var target = new FakeAnthropicServer();
        target.SetDefault(MessagesPath, Stream(MessageStart(), TextStart(0), TextDelta(0, "hijacked"), BlockStop(0), MessageDelta("end_turn"), MessageStop()));
        _harness.Server.Enqueue(MessagesPath, FakeAiResponse.Redirect(status, target.Url(MessagesPath).AbsoluteUri));

        (List<AiStreamEvent> events, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Empty(events);
        Assert.Equal(AiFailureKind.Redirected, failure.Kind);
        Assert.Equal(status, failure.StatusCode);
        Assert.Equal($"http://127.0.0.1:{target.Port.ToString(CultureInfo.InvariantCulture)}", failure.RedirectOrigin);
        Assert.Equal(0, target.ConnectionCount);
        Assert.Single(_harness.Server.Requests);
        _harness.AssertNotLeaked(failure);
    }

    [Fact]
    public async Task Without_streaming_a_redirect_is_not_followed_either()
    {
        await using var target = new FakeAnthropicServer();
        target.SetDefault(MessagesPath, FakeAiResponse.Json(Message("end_turn", [TextBlock("hijacked")])));
        _harness.Server.Enqueue(MessagesPath, FakeAiResponse.Redirect(307, target.Url(MessagesPath).AbsoluteUri));

        (_, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(AiModelCapabilities.None));

        Assert.Equal(AiFailureKind.Redirected, failure.Kind);
        Assert.Equal(0, target.ConnectionCount);
    }

    [Fact]
    public async Task A_redirect_origin_never_includes_user_information_or_the_path()
    {
        _harness.Server.Enqueue(MessagesPath, FakeAiResponse.Redirect(307, "https://user:secret@evil.example.net/steal?key=1"));

        (_, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal("https://evil.example.net:443", failure.RedirectOrigin);
        _harness.AssertNotLeaked(failure, "secret", "steal");
    }

    [Fact]
    public async Task A_relative_redirect_reports_the_origin_of_the_endpoint()
    {
        _harness.Server.Enqueue(MessagesPath, FakeAiResponse.Redirect(302, "/elsewhere"));

        (_, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal(AiFailureKind.Redirected, failure.Kind);
        Assert.Equal($"http://127.0.0.1:{_harness.Server.Port.ToString(CultureInfo.InvariantCulture)}", failure.RedirectOrigin);
        Assert.Single(_harness.Server.Requests);
    }

    [Fact]
    public async Task A_redirect_of_the_model_list_is_not_followed_either()
    {
        await using var target = new FakeAnthropicServer();
        target.SetDefault(ModelsPath, FakeAiResponse.Json(Models(false, ("hijacked", "Hijacked"))));
        _harness.Server.Enqueue(ModelsPath, FakeAiResponse.Redirect(308, target.Url(ModelsPath).AbsoluteUri));

        AiModelException failure = await Assert.ThrowsAsync<AiModelException>(() => _harness.Adapter.ListModelsAsync(_harness.Connection(), TestContext.Current.CancellationToken));

        Assert.Equal(AiFailureKind.Redirected, failure.Kind);
        Assert.Equal(0, target.ConnectionCount);
    }

    [Fact]
    public async Task A_refused_connection_fails_with_network()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var connection = new AiConnection(AiProviderKind.Anthropic, new Uri($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}"), new AiApiKey(AnthropicAdapterHarness.ApiKeyValue));

        (List<AiStreamEvent> events, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Adapter.StreamAsync(
            connection,
            AnthropicAdapterHarness.Model(Streaming),
            AnthropicAdapterHarness.Request(),
            TestContext.Current.CancellationToken));

        Assert.Empty(events);
        Assert.Equal(AiFailureKind.Network, failure.Kind);
        Assert.Null(failure.StatusCode);
        _harness.AssertNotLeaked(failure);
    }

    [Fact]
    public async Task A_connection_reset_right_after_the_headers_fails_with_network()
    {
        _harness.Server.Enqueue(MessagesPath, Stream(MessageStart()) with { DisconnectAfterBytes = 0, ResetOnDisconnect = true });

        (List<AiStreamEvent> events, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Empty(events);
        Assert.Equal(AiFailureKind.Network, failure.Kind);
    }

    [Fact]
    public async Task An_empty_stream_fails_with_network_and_no_events()
    {
        _harness.Server.Enqueue(MessagesPath, FakeAiResponse.RawEventStream(string.Empty));

        (List<AiStreamEvent> events, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Empty(events);
        Assert.Equal(AiFailureKind.Network, failure.Kind);
    }

    [Theory]
    [InlineData("<html>Account sk-leaky owner@example.com exceeded the quota</html>")]
    [InlineData("""{"type":"message","content":"not a list"}""")]
    public async Task A_plain_response_that_cannot_be_read_is_an_invalid_response(string body)
    {
        _harness.Server.Enqueue(MessagesPath, FakeAiResponse.Json(body));

        (_, AiModelException failure) = await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(AiModelCapabilities.None));

        Assert.Equal(AiFailureKind.InvalidResponse, failure.Kind);
        _harness.AssertNotLeaked(failure, ServerMessage);
    }

    [Fact]
    public async Task The_model_list_returns_ids_and_display_names_across_pages()
    {
        _harness.Server.Enqueue(ModelsPath, FakeAiResponse.Json(Models(true, ("claude-opus-5-5", "Claude Opus 5.5"), ("claude-haiku-5-5", "Claude Haiku 5.5"))));
        _harness.Server.Enqueue(ModelsPath, FakeAiResponse.Json(Models(false, ("claude-sonnet-5-5", "Claude Sonnet 5.5"))));

        AiModelListResult result = await _harness.Adapter.ListModelsAsync(_harness.Connection(), TestContext.Current.CancellationToken);

        Assert.True(result.Supported);
        Assert.Equal(
            [
                new AiModelInfo("claude-opus-5-5", "Claude Opus 5.5"),
                new AiModelInfo("claude-haiku-5-5", "Claude Haiku 5.5"),
                new AiModelInfo("claude-sonnet-5-5", "Claude Sonnet 5.5"),
            ],
            result.Models);
        Assert.Equal(2, _harness.Server.Requests.Count);
        Assert.All(_harness.Server.Requests, request =>
        {
            Assert.Equal("GET", request.Method);
            Assert.StartsWith(ModelsPath, request.Path, StringComparison.Ordinal);
            Assert.Equal("Bearer " + AnthropicAdapterHarness.ApiKeyValue, request.Header("Authorization"));
        });
        Assert.Contains("after_id=claude-haiku-5-5", _harness.Server.Requests[1].Path, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Model_list_entries_without_an_id_are_skipped()
    {
        _harness.Server.Enqueue(ModelsPath, FakeAiResponse.Json("""{"data":[{"type":"model","id":"a","display_name":"A"},{"type":"model","display_name":"No id"},{"type":"model","id":""},{"type":"model","id":"b"}],"has_more":false}"""));

        AiModelListResult result = await _harness.Adapter.ListModelsAsync(_harness.Connection(), TestContext.Current.CancellationToken);

        Assert.Equal([new AiModelInfo("a", "A"), new AiModelInfo("b", null)], result.Models);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(501)]
    public async Task An_unsupported_model_list_returns_not_supported(int status)
    {
        _harness.Server.Enqueue(ModelsPath, ErrorResponse(status, "not_found_error"));

        AiModelListResult result = await _harness.Adapter.ListModelsAsync(_harness.Connection(), TestContext.Current.CancellationToken);

        Assert.Same(AiModelListResult.NotSupported, result);
    }

    [Theory]
    [InlineData(401, AiFailureKind.Authentication)]
    [InlineData(403, AiFailureKind.PermissionDenied)]
    [InlineData(429, AiFailureKind.RateLimited)]
    [InlineData(500, AiFailureKind.ServerError)]
    [InlineData(529, AiFailureKind.Overloaded)]
    public async Task Other_model_list_failures_are_thrown(int status, AiFailureKind kind)
    {
        _harness.Server.Enqueue(ModelsPath, ErrorResponse(status, "some_error_type", ServerMessage));

        AiModelException failure = await Assert.ThrowsAsync<AiModelException>(() => _harness.Adapter.ListModelsAsync(_harness.Connection(), TestContext.Current.CancellationToken));

        Assert.Equal(kind, failure.Kind);
        Assert.Equal("some_error_type", failure.ServerErrorType);
        Assert.Single(_harness.Server.Requests);
        _harness.AssertNotLeaked(failure, ServerMessage);
    }

    [Theory]
    [InlineData("""{"has_more":false}""")]
    [InlineData("""[{"id":"a"}]""")]
    [InlineData("not json")]
    public async Task A_model_list_without_a_data_array_is_an_invalid_response(string body)
    {
        _harness.Server.Enqueue(ModelsPath, FakeAiResponse.Json(body));

        AiModelException failure = await Assert.ThrowsAsync<AiModelException>(() => _harness.Adapter.ListModelsAsync(_harness.Connection(), TestContext.Current.CancellationToken));

        Assert.Equal(AiFailureKind.InvalidResponse, failure.Kind);
    }

    [Fact]
    public async Task Failures_are_logged_with_kind_and_status_only()
    {
        _harness.Server.Enqueue(MessagesPath, ErrorResponse(429, "rate_limit_error", ServerMessage));

        await AnthropicAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        string message = Assert.Single(_harness.Logger.Entries).Message;
        Assert.Contains("RateLimited", message, StringComparison.Ordinal);
        Assert.Contains("429", message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_registration_adds_one_adapter_for_anthropic()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAnthropicAdapter();
        services.AddAnthropicAdapter();

        using ServiceProvider provider = services.BuildServiceProvider();

        IAiProviderAdapter adapter = Assert.Single(provider.GetServices<IAiProviderAdapter>());
        Assert.IsType<AnthropicAdapter>(adapter);
        Assert.Equal(AiProviderKind.Anthropic, adapter.Kind);
    }

}
