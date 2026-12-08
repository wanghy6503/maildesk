using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.OAuth;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Contacts.MicrosoftGraph;

/// <summary>Microsoft 通訊錄的相依注入註冊。</summary>
public static class MicrosoftContactsServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 Microsoft 帳號的通訊錄供應者（<see cref="MicrosoftContactsProvider"/>，以 <see cref="IAddressBookProvider"/> 加入列舉），
    /// 以及它需要的 OAuth 範圍元件（<see cref="OAuthServiceCollectionExtensions.AddOAuthScopes"/>：依範圍的權杖、漸進同意、已授予範圍的保存）。
    /// </summary>
    /// <remarks>
    /// 與 <c>AddContactSync</c> 的註冊順序不拘：同步協調在解析時才列舉供應者。請求使用專屬的 <see cref="HttpClient"/>：
    /// 不自動跟隨轉址（帶有權杖的請求不得被轉送到別處）、連線定期更換以反映 DNS 的變化；逾時由供應者以時間來源控制。
    /// </remarks>
    public static IServiceCollection AddMicrosoftContacts(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOAuthScopes();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAddressBookProvider, MicrosoftContactsProvider>(provider => new MicrosoftContactsProvider(
            new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5), UseCookies = false })
            {
                Timeout = Timeout.InfiniteTimeSpan,
            },
            provider.GetRequiredService<IOAuthAccessTokens>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<MicrosoftContactsProvider>>())));
        return services;
    }
}
