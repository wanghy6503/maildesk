using MailDesk.Core.Ai;

namespace MailDesk.Architecture.Tests.AdapterFixtures.Gateway;

/// <summary>正例：允許的命名空間中的型別可以呼叫配接器。只供規則本身的測試掃描，不會執行。</summary>
internal static class AllowedCaller
{
    public static Task<AiModelListResult> List(IAiProviderAdapter adapter, AiConnection connection) =>
        adapter.ListModelsAsync(connection, CancellationToken.None);
}
