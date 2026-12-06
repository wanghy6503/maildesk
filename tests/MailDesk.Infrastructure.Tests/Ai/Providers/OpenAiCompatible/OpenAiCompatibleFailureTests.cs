using System.Globalization;
using System.Net;
using System.Net.Sockets;
using MailDesk.Core.Ai;
using MailDesk.Infrastructure.Ai.Providers.OpenAiCompatible;
using MailDesk.Infrastructure.Tests.SampleData;
using MailDesk.ProtocolTesting.Ai;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Infrastructure.Tests.Ai.Providers.OpenAiCompatible;

/// <summary>OpenAI 相容配接器的失敗：HTTP 狀態、<c>retry-after</c>、轉址不跟隨、連線失敗、模型清單與註冊。</summary>
public sealed class OpenAiCompatibleFailureTests : IAsyncDisposable
{
    private const AiModelCapabilities Streaming = AiModelCapabilities.Streaming;
    private const string ChatPath = FakeOpenAiServer.ChatCompletionsPath;
    private const string ModelsPath = FakeOpenAiServer.ModelsPath;

    // 錯誤本文中的說明文字：不得出現在例外與日誌中
    private const string ServerMessage = "Account sk-leaky owner@example.com exceeded the quota";

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly OpenAiAdapterHarness _harness = new(new FixedTimeProvider(Now, TimeZoneInfo.Utc));

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Theory]
    [InlineData(400, AiFailureKind.InvalidRequest)]
    [InlineData(401, AiFailureKind.Authentication)]
    [InlineData(403, AiFailureKind.PermissionDenied)]
    [InlineData(404, AiFailureKind.ModelNotFound)]
    [InlineData(408, AiFailureKind.InvalidRequest)]
    [InlineData(413, AiFailureKind.ContextTooLong)]
    [InlineData(422, AiFailureKind.InvalidRequest)]
    [InlineData(429, AiFailureKind.RateLimited)]
    [InlineData(500, AiFailureKind.ServerError)]
    [InlineData(501, AiFailureKind.ServerError)]
    [InlineData(502, AiFailureKind.ServerError)]
    [InlineData(503, AiFailureKind.Overloaded)]
    [InlineData(504, AiFailureKind.ServerError)]
    [InlineData(529, AiFailureKind.Overloaded)]
    public async Task An_http_error_maps_to_its_kind_with_the_server_error_type_and_no_events(int status, AiFailureKind kind)
    {
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.Error(status, "some_error_type", "some_code", ServerMessage));

        (List<AiStreamEvent> events, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Empty(events);
        Assert.Equal(kind, failure.Kind);
        Assert.Equal(status, failure.StatusCode);
        Assert.Equal("some_error_type", failure.ServerErrorType);
        Assert.Null(failure.RetryAfter);
        Assert.Null(failure.RedirectOrigin);
        _harness.AssertNotLeaked(failure, ServerMessage, "sk-leaky", "owner@example.com");
    }

    [Fact]
    public async Task A_bad_request_for_an_overlong_context_is_context_too_long()
    {
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.Error(400, "invalid_request_error", "context_length_exceeded", ServerMessage));

        (_, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal(AiFailureKind.ContextTooLong, failure.Kind);
        Assert.Equal("invalid_request_error", failure.ServerErrorType);
    }

    [Fact]
    public async Task Without_an_error_type_the_error_code_is_reported()
    {
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.Error(429, null, "rate_limit_exceeded", ServerMessage));

        (_, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal("rate_limit_exceeded", failure.ServerErrorType);
    }

    [Theory]
    [InlineData("""{"error":{"message":"x","type":"type with spaces"}}""")]
    [InlineData("""{"error":{"message":"x","type":"配額不足"}}""")]
    [InlineData("""{"error":"model 'local-test-model' not found"}""")]
    [InlineData("<html><body>Bad gateway</body></html>")]
    [InlineData("")]
    public async Task An_error_body_without_a_code_like_type_still_maps_by_status(string body)
    {
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.Json(body, 404) with { ContentType = "text/plain" });

        (_, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal(AiFailureKind.ModelNotFound, failure.Kind);
        Assert.Null(failure.ServerErrorType);
        _harness.AssertNotLeaked(failure, "type with spaces", "配額不足", "Bad gateway");
    }

    [Theory]
    [InlineData(429, AiFailureKind.RateLimited)]
    [InlineData(503, AiFailureKind.Overloaded)]
    [InlineData(529, AiFailureKind.Overloaded)]
    public async Task Retry_after_in_seconds_is_reported(int status, AiFailureKind kind)
    {
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.Error(status, "rate_limit_error") with { Headers = [("Retry-After", "7")] });

        (_, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal(kind, failure.Kind);
        Assert.Equal(TimeSpan.FromSeconds(7), failure.RetryAfter);
    }

    [Fact]
    public async Task Retry_after_as_an_http_date_is_measured_from_the_injected_clock()
    {
        string date = Now.AddSeconds(30).ToString("R", CultureInfo.InvariantCulture);
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.Error(503, "overloaded_error") with { Headers = [("Retry-After", date)] });

        (_, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal(TimeSpan.FromSeconds(30), failure.RetryAfter);
    }

    [Fact]
    public async Task Retry_after_as_a_date_in_the_past_is_zero()
    {
        string date = Now.AddMinutes(-5).ToString("R", CultureInfo.InvariantCulture);
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.Error(429, "rate_limit_error") with { Headers = [("Retry-After", date)] });

        (_, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal(TimeSpan.Zero, failure.RetryAfter);
    }

    [Fact]
    public async Task An_error_object_in_a_successful_json_response_fails_with_its_kind()
    {
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.Json(OpenAiPayloads.Error("authentication_error", "invalid_api_key", ServerMessage)));

        (_, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(AiModelCapabilities.None));

        Assert.Equal(AiFailureKind.Authentication, failure.Kind);
        Assert.Equal("authentication_error", failure.ServerErrorType);
        _harness.AssertNotLeaked(failure, ServerMessage);
    }

    [Fact]
    public async Task A_plain_response_that_is_not_json_is_an_invalid_response()
    {
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.Json("<html>" + ServerMessage + "</html>"));

        (_, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(AiModelCapabilities.None));

        Assert.Equal(AiFailureKind.InvalidResponse, failure.Kind);
        _harness.AssertNotLeaked(failure, ServerMessage);
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task A_redirect_is_not_followed_and_the_target_receives_nothing(int status)
    {
        await using var target = new FakeOpenAiServer();
        target.SetDefault(ChatPath, FakeAiResponse.EventStream(OpenAiPayloads.Text("hijacked"), OpenAiPayloads.Finish("stop"), OpenAiPayloads.Done));
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.Redirect(status, target.Url(ChatPath).AbsoluteUri));

        (List<AiStreamEvent> events, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Empty(events);
        Assert.Equal(AiFailureKind.Redirected, failure.Kind);
        Assert.Equal(status, failure.StatusCode);
        Assert.Equal($"http://127.0.0.1:{target.Port.ToString(CultureInfo.InvariantCulture)}", failure.RedirectOrigin);
        Assert.Equal(0, target.ConnectionCount);
        Assert.Empty(target.Requests);
        Assert.Single(_harness.Server.Requests);
    }

    [Fact]
    public async Task A_redirect_origin_never_includes_user_information_or_the_path()
    {
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.Redirect(307, "https://user:secret@evil.example.net/steal?key=1"));

        (_, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal("https://evil.example.net:443", failure.RedirectOrigin);
        _harness.AssertNotLeaked(failure, "secret", "steal");
    }

    [Fact]
    public async Task A_relative_redirect_reports_the_origin_of_the_endpoint()
    {
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.Redirect(302, "/elsewhere"));

        (_, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal($"http://127.0.0.1:{_harness.Server.Port.ToString(CultureInfo.InvariantCulture)}", failure.RedirectOrigin);
        Assert.Single(_harness.Server.Requests);
    }

    [Fact]
    public async Task A_redirect_of_the_model_list_is_not_followed_either()
    {
        await using var target = new FakeOpenAiServer();
        target.SetDefault(ModelsPath, FakeAiResponse.Json(OpenAiPayloads.Models("hijacked")));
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
        var connection = new AiConnection(AiProviderKind.OpenAiCompatible, new Uri($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/v1"), new AiApiKey(OpenAiAdapterHarness.ApiKeyValue));

        (List<AiStreamEvent> events, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Adapter.StreamAsync(
            connection,
            OpenAiAdapterHarness.Model(Streaming),
            OpenAiAdapterHarness.Request(),
            TestContext.Current.CancellationToken));

        Assert.Empty(events);
        Assert.Equal(AiFailureKind.Network, failure.Kind);
        Assert.Null(failure.StatusCode);
        _harness.AssertNotLeaked(failure);
    }

    [Fact]
    public async Task A_connection_reset_right_after_the_headers_fails_with_network()
    {
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.EventStream(OpenAiPayloads.Done) with { DisconnectAfterBytes = 0, ResetOnDisconnect = true });

        (_, AiModelException failure) = await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        Assert.Equal(AiFailureKind.Network, failure.Kind);
    }

    [Fact]
    public async Task The_model_list_returns_the_ids_in_order()
    {
        _harness.Server.Enqueue(ModelsPath, FakeAiResponse.Json(OpenAiPayloads.Models("llama3.2:latest", "qwen3:8b")));

        AiModelListResult result = await _harness.Adapter.ListModelsAsync(_harness.Connection(), TestContext.Current.CancellationToken);

        Assert.True(result.Supported);
        Assert.Equal([new AiModelInfo("llama3.2:latest", null), new AiModelInfo("qwen3:8b", null)], result.Models);
        FakeAiRequest request = Assert.Single(_harness.Server.Requests);
        Assert.Equal("GET", request.Method);
        Assert.Equal(ModelsPath, request.Path);
        Assert.Equal("Bearer " + OpenAiAdapterHarness.ApiKeyValue, request.Header("Authorization"));
    }

    [Fact]
    public async Task Model_list_entries_without_an_id_are_skipped()
    {
        _harness.Server.Enqueue(ModelsPath, FakeAiResponse.Json("""{"data":[{"id":"a"},{"object":"model"},{"id":""},{"id":7},"text",{"id":"b"}]}"""));

        AiModelListResult result = await _harness.Adapter.ListModelsAsync(_harness.Connection(), TestContext.Current.CancellationToken);

        Assert.Equal(["a", "b"], result.Models.Select(model => model.Id));
    }

    [Theory]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(501)]
    public async Task An_unsupported_model_list_returns_not_supported_and_a_typed_model_id_still_works(int status)
    {
        _harness.Server.Enqueue(ModelsPath, FakeAiResponse.Error(status, "not_found_error"));
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.EventStream(OpenAiPayloads.Text("OK"), OpenAiPayloads.Finish("stop"), OpenAiPayloads.Done));

        AiModelListResult result = await _harness.Adapter.ListModelsAsync(_harness.Connection(), TestContext.Current.CancellationToken);
        List<AiStreamEvent> events = await OpenAiAdapterHarness.CollectAsync(_harness.Adapter.StreamAsync(
            _harness.Connection(),
            new AiModelSettings("typed-by-hand:7b", Streaming, 256),
            OpenAiAdapterHarness.Request(),
            TestContext.Current.CancellationToken));

        Assert.Same(AiModelListResult.NotSupported, result);
        OpenAiAdapterHarness.AssertCompleted(events[^1], AiFinishReason.EndTurn, new AiTextContent("OK"));
        Assert.Equal("typed-by-hand:7b", (string?)_harness.Server.Requests[^1].Json["model"]);
    }

    [Theory]
    [InlineData(401, AiFailureKind.Authentication)]
    [InlineData(403, AiFailureKind.PermissionDenied)]
    [InlineData(429, AiFailureKind.RateLimited)]
    [InlineData(500, AiFailureKind.ServerError)]
    [InlineData(503, AiFailureKind.Overloaded)]
    public async Task Other_model_list_failures_are_thrown(int status, AiFailureKind kind)
    {
        _harness.Server.Enqueue(ModelsPath, FakeAiResponse.Error(status, "some_error_type", message: ServerMessage));

        AiModelException failure = await Assert.ThrowsAsync<AiModelException>(() => _harness.Adapter.ListModelsAsync(_harness.Connection(), TestContext.Current.CancellationToken));

        Assert.Equal(kind, failure.Kind);
        Assert.Equal("some_error_type", failure.ServerErrorType);
        _harness.AssertNotLeaked(failure, ServerMessage);
    }

    [Theory]
    [InlineData("""{"object":"list"}""")]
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
        _harness.Server.Enqueue(ChatPath, FakeAiResponse.Error(429, "rate_limit_error", message: ServerMessage));

        await OpenAiAdapterHarness.CollectUntilFailureAsync(_harness.Stream(Streaming));

        string message = Assert.Single(_harness.Logger.Entries).Message;
        Assert.Contains("RateLimited", message, StringComparison.Ordinal);
        Assert.Contains("429", message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_registration_adds_one_adapter_for_openai_compatible_endpoints()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOpenAiCompatibleAdapter();
        services.AddOpenAiCompatibleAdapter();

        using ServiceProvider provider = services.BuildServiceProvider();

        IAiProviderAdapter adapter = Assert.Single(provider.GetServices<IAiProviderAdapter>());
        Assert.IsType<OpenAiCompatibleAdapter>(adapter);
        Assert.Equal(AiProviderKind.OpenAiCompatible, adapter.Kind);
    }
}
