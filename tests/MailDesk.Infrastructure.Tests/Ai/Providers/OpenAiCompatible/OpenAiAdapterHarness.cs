using MailDesk.Core.Ai;
using MailDesk.Infrastructure.Ai.Providers.OpenAiCompatible;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.ProtocolTesting.Ai;

namespace MailDesk.Infrastructure.Tests.Ai.Providers.OpenAiCompatible;

/// <summary>以本機的假伺服器測試 OpenAI 相容配接器的共用設定：配接器、連線、模型設定檔、請求與收集事件。</summary>
internal sealed class OpenAiAdapterHarness : IAsyncDisposable
{
    /// <summary>測試用的金鑰；用來檢查它不會出現在例外與日誌中。</summary>
    public const string ApiKeyValue = "sk-test-0123456789abcdef-secret";

    /// <summary>送給伺服器的模型識別碼。</summary>
    public const string ModelId = "local-test-model";

    public OpenAiAdapterHarness(TimeProvider? time = null)
    {
        Adapter = new OpenAiCompatibleAdapter(OpenAiCompatibleAdapter.CreateHttpClient(), time ?? TimeProvider.System, Logger);
    }

    public FakeOpenAiServer Server { get; } = new();

    public RecordingLogger<OpenAiCompatibleAdapter> Logger { get; } = new();

    public OpenAiCompatibleAdapter Adapter { get; }

    public AiConnection Connection(bool withKey = true) =>
        new(AiProviderKind.OpenAiCompatible, Server.BaseAddress, withKey ? new AiApiKey(ApiKeyValue) : null);

    /// <summary>模型設定檔；推理強度一律設定，以檢查它從不送出。</summary>
    public static AiModelSettings Model(AiModelCapabilities capabilities, AiTokenLimitField limitField = AiTokenLimitField.MaxTokens) =>
        new(ModelId, capabilities, 512, AiEffort.High, limitField);

    public static AiModelRequest Request(string question = "Summarize the email.") => new()
    {
        Instructions = "You are a careful assistant.",
        Messages = [AiMessage.User(question)],
    };

    public IAsyncEnumerable<AiStreamEvent> Stream(AiModelCapabilities capabilities, AiModelRequest? request = null) =>
        Adapter.StreamAsync(Connection(), Model(capabilities), request ?? Request(), TestContext.Current.CancellationToken);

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

    /// <summary>結束事件的原因、模型與助手訊息的內容。</summary>
    public static void AssertCompleted(AiStreamEvent item, AiFinishReason reason, params AiContent[] content)
    {
        AiResponseCompleted completed = Assert.IsType<AiResponseCompleted>(item);
        Assert.Equal(reason, completed.Reason);
        Assert.Equal(OpenAiPayloads.DefaultModel, completed.ResponseModel);
        Assert.Null(completed.RefusalCategory);
        Assert.Equal(AiRole.Assistant, completed.AssistantMessage.Role);
        Assert.Equal(content, completed.AssistantMessage.Content);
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
