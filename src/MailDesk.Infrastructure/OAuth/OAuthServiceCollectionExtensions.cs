using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Accounts;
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
        services.TryAddSingleton<IOAuthAuthorizer>(provider => new OAuthAuthorizer(
            provider.GetRequiredService<OAuthTokenManager>(),
            provider.GetRequiredService<ISecretStore>(),
            provider.GetRequiredService<ISystemBrowser>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<OAuthAuthorizer>>()));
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
