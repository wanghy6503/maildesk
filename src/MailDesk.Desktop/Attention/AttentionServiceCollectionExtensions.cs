using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Desktop.Attention;

/// <summary>把需要處理中心的來源註冊進相依注入容器。</summary>
internal static class AttentionServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="AttentionShell"/>（單一實例）：帳號、健康檢查、還原後的暫停、被停用的規則、失敗的智慧整理、
    /// 需要重建的全文索引與改用預設值的設定檔。主視窗接上外殼之後呼叫 <see cref="AttentionShell.Start"/>。
    /// </summary>
    public static IServiceCollection AddAttentionCenter(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(AttentionShell.Create);
        return services;
    }
}
