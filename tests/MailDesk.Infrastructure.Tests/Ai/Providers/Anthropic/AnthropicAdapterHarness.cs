using MailDesk.Core.Ai;
using MailDesk.Infrastructure.Ai.Providers.Anthropic;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.ProtocolTesting.Ai;

namespace MailDesk.Infrastructure.Tests.Ai.Providers.Anthropic;

/// <summary>以本機的假伺服器測試 Anthropic 配接器的共用設定：配接器、連線、模型設定檔、請求與收集事件。</summary>
internal sealed class AnthropicAdapterHarness : IAsyncDisposable
{
    /// <summary>測試用的金鑰；用來檢查它不會出現在例外與日誌中。</summary>
    public const string ApiKeyValue = "sk-ant-test-0123456789abcdef-secret";

    /// <summary>送給伺服器的模型識別碼。</summary>
    public const string ModelId = "claude-test-model";

    public AnthropicAdapterHarness(TimeProvider? time = null)
    {
        Adapter = new AnthropicAdapter(time ?? TimeProvider.System, Logger);
    }

    public FakeAnthropicServer Server { get; } = new();

    public RecordingLogger<AnthropicAdapter> Logger { get; } = new();

    public AnthropicAdapter Adapter { get; }

    public AiConnection Connection(bool withKey = true) =>
        new(AiProviderKind.Anthropic, Server.BaseAddress, withKey ? new AiApiKey(ApiKeyValue) : null);

    /// <summary>模型設定檔；沒有推理強度、不開啟拒絕時的改用。</summary>
    public static AiModelSettings Model(AiModelCapabilities capabilities) => new(ModelId, capabilities, 512);

    public static AiModelRequest Request(string question = "Summarize the email.") => new()
    {
        Instructions = "You are a careful assistant.",
        Messages = [AiMessage.User(question)],
    };

    public IAsyncEnumerable<AiStreamEvent> Stream(AiModelCapabilities capabilities, AiModelRequest? request = null) =>
        Adapter.StreamAsync(Connection(), Model(capabilities), request ?? Request(), TestContext.Current.CancellationToken);

    public IAsyncEnumerable<AiStreamEvent> Stream(AiModelSettings model, AiModelRequest? request = null) =>
        Adapter.StreamAsync(Connection(), model, request ?? Request(), TestContext.Current.CancellationToken);

    public static async Task<List<AiStreamEvent>> CollectAsync(IAsyncEnumerable<AiStreamEvent> stream)
    {
        List<AiStreamEvent> events = [];
        await foreach (AiStreamEvent item in stream)
        {
            events.Add(item);
        }

        return events;
    }

    /// <summary>收集事件直到串流擲出 <see cref="AiModelException"/>；正常結束時測試失敗。</summary>
    public static async Task<(List<AiStreamEvent> Events, AiModelException Failure)> CollectUntilFailureAsync(IAsyncEnumerable<AiStreamEvent> stream)
    {
        List<AiStreamEvent> events = [];
        AiModelException failure = await Assert.ThrowsAsync<AiModelException>(async () =>
        {
            await foreach (AiStreamEvent item in stream)
            {
                events.Add(item);
            }
        });
        return (events, failure);
    }

    /// <summary>結束事件；檢查角色並傳回它，內容由各測試自行比對。</summary>
    public static AiResponseCompleted AssertCompleted(AiStreamEvent item, AiFinishReason reason, string? model = AnthropicPayloads.DefaultModel)
    {
        AiResponseCompleted completed = Assert.IsType<AiResponseCompleted>(item);
        Assert.Equal(reason, completed.Reason);
        Assert.Equal(model, completed.ResponseModel);
        Assert.Equal(AiRole.Assistant, completed.AssistantMessage.Role);
        return completed;
    }

    /// <summary>助手訊息中這個配接器的不透明內容（必須正好一個）。</summary>
    public static AiOpaqueContent Opaque(AiResponseCompleted completed)
    {
        AiOpaqueContent opaque = Assert.Single(completed.AssistantMessage.Content.OfType<AiOpaqueContent>());
        Assert.Equal(AiProviderKind.Anthropic, opaque.Provider);
        return opaque;
    }

    /// <summary>金鑰與指定的文字都沒有出現在例外（含內部例外）與日誌中。</summary>
    public void AssertNotLeaked(Exception exception, params string[] secrets)
    {
        string[] all = [ApiKeyValue, .. secrets];
        string text = exception.ToString();
        Assert.All(all, secret => Assert.DoesNotContain(secret, text, StringComparison.Ordinal));
        Assert.All(Logger.Entries, entry => Assert.All(all, secret => Assert.DoesNotContain(secret, entry.Message, StringComparison.Ordinal)));
    }

    public async ValueTask DisposeAsync()
    {
        Adapter.Dispose();
        await Server.DisposeAsync();
    }
}
