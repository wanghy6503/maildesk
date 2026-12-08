using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Contacts.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>把 OAuth 與連線憑證的元件註冊進相依注入容器。</summary>
public static class OAuthServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="OAuthTokenManager"/>、<see cref="IOAuthAuthorizer"/>、<see cref="IOAuthClientRegistry"/>、
    /// <see cref="IMailCredentialSource"/> 與以系統預設瀏覽器開啟網址的 <see cref="ISystemBrowser"/>（已註冊其他實作時保留它）。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有 <see cref="ISecretStore"/>、儲存的 <c>IStorageWriter</c> 與 <c>IStorageReader</c>，以及日誌。
    /// 權杖請求使用專屬的 <see cref="HttpClient"/>：不自動跟隨轉址（帶有機密的請求不得被轉送到別處），
    /// 連線定期更換以反映 DNS 的變化；逾時由權杖管理以時間來源控制。
    /// </remarks>
    public static IServiceCollection AddOAuth(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ISystemBrowser>(provider => new ShellSystemBrowser(provider.GetRequiredService<ILogger<ShellSystemBrowser>>()));

        // 快取與進行中的刷新以實例保存，所以整個程序只有一個
        services.TryAddSingleton(provider => new OAuthTokenManager(
            CreateHttpClient(),
            provider.GetRequiredService<ISecretStore>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<OAuthTokenManager>>()));
        services.TryAddSingleton(provider => new OAuthAuthorizer(
            provider.GetRequiredService<OAuthTokenManager>(),
            provider.GetRequiredService<ISecretStore>(),
            provider.GetRequiredService<ISystemBrowser>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<OAuthAuthorizer>>()));
        services.TryAddSingleton<IOAuthAuthorizer>(provider => provider.GetRequiredService<OAuthAuthorizer>());
        services.TryAddSingleton<IOAuthClientRegistry>(provider => new OAuthClientRegistry(
            provider.GetRequiredService<Storage.IStorageWriter>(),
            provider.GetRequiredService<Storage.IStorageReader>(),
            provider.GetRequiredService<ISecretStore>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<OAuthClientRegistry>>()));
        services.TryAddSingleton<IMailCredentialSource>(provider => new MailCredentialSource(
            provider.GetRequiredService<ISecretStore>(),
            provider.GetRequiredService<OAuthTokenManager>()));
        return services;
    }

    /// <summary>
    /// 註冊 <see cref="AddOAuth"/> 與郵件以外的授權範圍：依範圍取得權杖（<see cref="IOAuthAccessTokens"/>）、已授予範圍的保存
    /// （<see cref="IOAuthScopeGrants"/>，通訊錄與行事曆的區段）、漸進同意（<see cref="IOAuthScopeConsent"/>），
    /// 以及 Google 行事曆的權杖（<see cref="ICalendarAccessTokens"/>，行事曆同步據此讓 Google 帳號可以開啟同步）。
    /// </summary>
    /// <remarks>
    /// 已授予的範圍存在通訊錄同步（<see cref="ContactSyncCoordinator"/>）與行事曆的儲存（<see cref="CalendarStore"/>）中，
    /// 兩者在解析時才取用，註冊的順序不拘；沒有註冊的那一種讀到的是沒有授予。已註冊過時不覆寫。
    /// </remarks>
    public static IServiceCollection AddOAuthScopes(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOAuth();
        services.TryAddSingleton<IOAuthAccessTokens>(provider => new OAuthAccessTokens(provider.GetRequiredService<OAuthTokenManager>()));
        services.TryAddSingleton<IOAuthScopeGrants>(provider => new OAuthScopeGrants(provider.GetService<ContactSyncCoordinator>(), provider.GetService<CalendarStore>()));
        services.TryAddSingleton<IOAuthScopeConsent>(provider => new OAuthScopeConsent(
            provider.GetRequiredService<OAuthAuthorizer>(),
            provider.GetRequiredService<OAuthTokenManager>(),
            provider.GetRequiredService<ISecretStore>(),
            provider.GetRequiredService<IAccountSettingsStore>(),
            provider.GetRequiredService<Storage.IStorageReader>(),
            provider.GetRequiredService<IOAuthScopeGrants>(),
            provider.GetRequiredService<ILogger<OAuthScopeConsent>>()));
        services.TryAddSingleton<ICalendarAccessTokens>(provider => new CalendarAccessTokens(
            provider.GetRequiredService<IAccountSettingsStore>(),
            provider.GetRequiredService<IOAuthAccessTokens>(),
            provider.GetRequiredService<IOAuthScopeGrants>()));
        return services;
    }

    private static HttpClient CreateHttpClient() =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseCookies = false,
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
}
