using System.Runtime.CompilerServices;
using MailDesk.Core.Ai;

namespace MailDesk.Architecture.Tests.AdapterFixtures;

/// <summary>反例：在閘道之外呼叫配接器的各種寫法，規則必須全部抓到。只供規則本身的測試掃描，不會執行。</summary>
internal static class AdapterBypass
{
    public static IAsyncEnumerable<AiStreamEvent> ThroughTheInterface(IAiProviderAdapter adapter, AiConnection connection, AiModelSettings model, AiModelRequest request) =>
        adapter.StreamAsync(connection, model, request, CancellationToken.None);

    public static AiProviderKind ThroughTheKind(IAiProviderAdapter adapter) => adapter.Kind;

    public static Task<AiModelListResult> ThroughTheConcreteType(BypassAdapter adapter, AiConnection connection) =>
        adapter.ListModelsAsync(connection, CancellationToken.None);

    public static Func<AiConnection, CancellationToken, Task<AiModelListResult>> ThroughAMethodGroup(IAiProviderAdapter adapter) => adapter.ListModelsAsync;

    public static async Task<int> ThroughAnAsyncMethod(IAiProviderAdapter adapter, AiConnection connection, AiModelSettings model, AiModelRequest request)
    {
        int count = 0;
        await foreach (AiStreamEvent streamEvent in adapter.StreamAsync(connection, model, request, CancellationToken.None))
        {
            count += streamEvent is AiTextDelta ? 1 : 0;
        }

        return count;
    }

    /// <summary>建構配接器（例如相依注入的註冊）不是呼叫它的成員。</summary>
    public static IAiProviderAdapter Construct() => new BypassAdapter();
}

/// <summary>反例使用的配接器；它呼叫自己的成員不算違規。</summary>
internal sealed class BypassAdapter : IAiProviderAdapter
{
    public AiProviderKind Kind => AiProviderKind.OpenAiCompatible;

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiConnection connection, AiModelSettings model, AiModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        AiModelListResult models = await ListModelsAsync(connection, cancellationToken);
        yield return new AiTextDelta(models.Supported ? Kind.ToString() : string.Empty);
    }

    public Task<AiModelListResult> ListModelsAsync(AiConnection connection, CancellationToken cancellationToken) => Task.FromResult(AiModelListResult.NotSupported);
}
