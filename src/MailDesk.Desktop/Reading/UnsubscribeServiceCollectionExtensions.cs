using MailDesk.Core.Reading;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Reading.Safety;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Desktop.Reading;

/// <summary>把閱讀窗格卡片上的「退訂」註冊進相依注入容器。</summary>
public static class UnsubscribeServiceCollectionExtensions
{
    /// <summary>
    /// 註冊主視窗的 <see cref="UnsubscribeActions"/>（已註冊時保留）。閱讀窗格的 ViewModel 由容器建立時取得它，
    /// 有退訂方式的郵件卡片因此提供「退訂」；沒有註冊時卡片不提供。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有主視窗的 <see cref="ConfirmationService"/>、<see cref="ToastService"/> 與 <see cref="LinkConfirmation"/>（<c>AddReaderHost</c>）。
    /// <see cref="IOneClickUnsubscriber"/>（<c>AddOneClickUnsubscribe</c>）是選用的：沒有時不提供一鍵退訂，依其餘的優先序選擇；
    /// <see cref="IComposeLauncher"/> 在第一次以 <c>mailto:</c> 退訂時才取得，沒有時（以範例資料啟動）改交給連結確認。
    /// 獨立閱讀視窗不使用這個註冊：每個視窗以自己的確認服務與連結確認另建一份，確認顯示在那個視窗上。
    /// </remarks>
    public static IServiceCollection AddUnsubscribeInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(provider => new UnsubscribeActions(
            provider.GetRequiredService<ConfirmationService>(),
            provider.GetRequiredService<ToastService>(),
            provider.GetRequiredService<LinkConfirmation>(),
            provider.GetService<IOneClickUnsubscriber>(),
            provider.GetService<IComposeLauncher>));
        return services;
    }
}
