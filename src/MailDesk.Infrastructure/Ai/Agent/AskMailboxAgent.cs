using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Agent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Agent;

/// <summary>
/// <see cref="IAskMailboxAgent"/> 的實作：每個對話一個 <see cref="AskMailboxConversation"/>，對話只存在記憶體。
/// 代理迴圈只使用閘道（所有請求都經過它的佇列、預算、同意與用量紀錄）與信箱工具（授權、輸出閘門與稽核），
/// 不參考任何會造成副作用的服務。
/// </summary>
public sealed class AskMailboxAgent : IAskMailboxAgent
{
    private readonly IAiGateway _gateway;
    private readonly IMailboxTools _tools;
    private readonly AskMailboxLimits _limits;
    private readonly ILogger<AskMailboxAgent> _logger;

    /// <param name="gateway">AI 閘道。</param>
    /// <param name="tools">信箱工具；以 <see cref="AiClientKind.Assistant"/> 的授權呼叫。</param>
    /// <param name="limits">每個問題的上限。</param>
    /// <param name="logger">日誌：只記錄工作階段、狀態、輪數、工具呼叫數、token 數與耗時。</param>
    public AskMailboxAgent(IAiGateway gateway, IMailboxTools tools, AskMailboxLimits limits, ILogger<AskMailboxAgent> logger)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentOutOfRangeException.ThrowIfNegative(limits.MaxToolRounds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limits.MaxInputTokens);
        _gateway = gateway;
        _tools = tools;
        _limits = limits;
        _logger = logger;
    }

    /// <inheritdoc/>
    public IAskMailboxConversation StartConversation() => new AskMailboxConversation(_gateway, _tools, _limits, _logger);
}

/// <summary>把「詢問信箱」的代理迴圈註冊進相依注入容器。</summary>
public static class AskMailboxServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IAskMailboxAgent"/>（單一實例）與預設的上限（<see cref="AskMailboxLimits.Default"/>，已註冊過時沿用）。
    /// 容器中必須另有 <see cref="IAiGateway"/>（<c>AddAiGateway</c>）與 <see cref="IMailboxTools"/>（<c>AddMailboxAccess</c>）。
    /// 以範例資料執行時沒有閘道，不要呼叫。
    /// </summary>
    public static IServiceCollection AddAskMailbox(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(AskMailboxLimits.Default);
        services.TryAddSingleton<IAskMailboxAgent>(provider => new AskMailboxAgent(
            provider.GetRequiredService<IAiGateway>(),
            provider.GetRequiredService<IMailboxTools>(),
            provider.GetRequiredService<AskMailboxLimits>(),
            provider.GetRequiredService<ILogger<AskMailboxAgent>>()));
        return services;
    }
}
