using MailDesk.Core.Ai;
using MailDesk.ProtocolTesting.Ai;
using static MailDesk.ProtocolTesting.Ai.AnthropicPayloads;

namespace MailDesk.Infrastructure.Tests.Ai.Providers.Anthropic;

/// <summary>改變整個程序的環境變數的測試；與其他測試同時執行會影響它們，所以單獨執行。</summary>
[CollectionDefinition(nameof(ProcessEnvironmentCredentials), DisableParallelization = true)]
public sealed class ProcessEnvironmentCredentials;

/// <summary>SDK 不從環境取得認證：金鑰只來自連線，沒有金鑰的連線不送任何認證。</summary>
[Collection(nameof(ProcessEnvironmentCredentials))]
public sealed class AnthropicCredentialTests : IAsyncDisposable
{
    private const string EnvironmentKey = "sk-ant-environment-key-must-not-leak";
    private const string EnvironmentToken = "environment-token-must-not-leak";

    private static readonly string[] CredentialVariables = ["ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL"];

    private readonly AnthropicAdapterHarness _harness = new();
    private readonly Dictionary<string, string?> _saved = CredentialVariables.ToDictionary(name => name, Environment.GetEnvironmentVariable);

    public AnthropicCredentialTests()
    {
        _harness.Server.SetDefault(FakeAnthropicServer.MessagesPath, Stream(MessageStart(), MessageDelta("end_turn"), MessageStop()));
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", EnvironmentKey);
        Environment.SetEnvironmentVariable("ANTHROPIC_AUTH_TOKEN", EnvironmentToken);
        Environment.SetEnvironmentVariable("ANTHROPIC_BASE_URL", "https://api.example.com");
    }

    public async ValueTask DisposeAsync()
    {
        foreach ((string name, string? value) in _saved)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        await _harness.DisposeAsync();
    }

    [Fact]
    public async Task A_connection_without_a_key_sends_no_credential_even_when_the_environment_has_one()
    {
        await AnthropicAdapterHarness.CollectAsync(_harness.Adapter.StreamAsync(
            _harness.Connection(withKey: false),
            AnthropicAdapterHarness.Model(AiModelCapabilities.Streaming),
            AnthropicAdapterHarness.Request(),
            TestContext.Current.CancellationToken));

        FakeAiRequest request = Assert.Single(_harness.Server.Requests);
        Assert.Null(request.Header("Authorization"));
        Assert.Null(request.Header("x-api-key"));
        Assert.All(request.Headers, header => Assert.DoesNotContain("must-not-leak", header.Value, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_connection_key_is_used_instead_of_the_environment_and_the_connection_address_is_used()
    {
        await AnthropicAdapterHarness.CollectAsync(_harness.Stream(AiModelCapabilities.Streaming));

        FakeAiRequest request = Assert.Single(_harness.Server.Requests);
        Assert.Equal("Bearer " + AnthropicAdapterHarness.ApiKeyValue, request.Header("Authorization"));
        Assert.All(request.Headers, header => Assert.DoesNotContain("must-not-leak", header.Value, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_model_list_without_a_key_sends_no_credential_either()
    {
        _harness.Server.Enqueue(FakeAnthropicServer.ModelsPath, FakeAiResponse.Json(Models(false, ("claude-a", "Claude A"))));

        await _harness.Adapter.ListModelsAsync(_harness.Connection(withKey: false), TestContext.Current.CancellationToken);

        FakeAiRequest request = Assert.Single(_harness.Server.Requests);
        Assert.Null(request.Header("Authorization"));
        Assert.Null(request.Header("x-api-key"));
    }
}
