using System.Diagnostics;
using MailDesk.Core.Accounts;
using MailDesk.Core.Restore;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Accounts;

/// <summary>把帳號的用例、登入檢查與機密清理註冊進相依注入容器。</summary>
public static class AccountServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IAccountUseCases"/>、帳號設定資料的讀取（<see cref="IAccountProfiles"/>）、<see cref="ISignInCheck"/>、帳號連線設定的讀寫（已註冊其他實作時保留它）、
    /// IMAP 與 SMTP 的連線建立、機密的參照來源（帳號的連線設定與 OAuth 用戶端登錄），以及機密清理：
    /// <see cref="SecretCleanup"/> 與登錄為主機服務的 <see cref="SecretCleanupService"/>（主機啟動後在背景清理一次，
    /// 只刪除建立於這個程序啟動之前的機密）。之後新增的機密種類以 <c>AddSingleton&lt;ISecretReferenceSource&gt;</c> 加入自己的來源。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存（<c>AddMailboxStorage</c>）、<see cref="ISecretStore"/>、OAuth（<c>AddOAuth</c>）、
    /// 同步（<c>AddMailSync</c> 的 <see cref="IMailSyncService"/>）、<see cref="ProfileLayout"/> 與日誌。
    /// 資料庫必須在啟動主機之前移轉：機密清理讀取帳號的設定。
    /// </remarks>
    public static IServiceCollection AddAccountUseCases(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddMailProtocols();
        services.TryAddSingleton<IAccountSettingsStore>(provider => new AccountSettingsStore(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<ILogger<AccountSettingsStore>>()));
        services.TryAddSingleton<ISignInCheck>(provider => new MailSignInCheck(
            provider.GetRequiredService<ImapConnector>(),
            provider.GetRequiredService<SmtpConnector>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<MailSignInCheck>>()));
        services.TryAddSingleton<IAccountUseCases>(provider => new AccountUseCases(new AccountUseCaseDependencies
        {
            Writer = provider.GetRequiredService<IStorageWriter>(),
            Reader = provider.GetRequiredService<IStorageReader>(),
            Store = provider.GetRequiredService<MailStore>(),
            Content = provider.GetRequiredService<ContentStore>(),
            ContentSources = [.. provider.GetServices<IContentReferenceSource>()],
            Settings = provider.GetRequiredService<IAccountSettingsStore>(),
            Secrets = provider.GetRequiredService<ISecretStore>(),
            OAuth = provider.GetRequiredService<IOAuthAuthorizer>(),
            OAuthClients = provider.GetRequiredService<IOAuthClientRegistry>(),
            SignInCheck = provider.GetRequiredService<ISignInCheck>(),
            Sync = provider.GetRequiredService<IMailSyncService>(),
            Logger = provider.GetRequiredService<ILogger<AccountUseCases>>(),
            RestoreHold = provider.GetService<IRestoreHold>(),
            CredentialListeners = [.. provider.GetServices<IAccountCredentialsListener>()],
        }));
        services.TryAddSingleton<IAccountProfiles>(provider => new AccountProfileReader(provider.GetRequiredService<IStorageReader>()));

        services.AddSingleton<ISecretReferenceSource>(provider => new AccountSettingsSecretSource(provider.GetRequiredService<IStorageReader>()));
        services.AddSingleton<ISecretReferenceSource>(provider => new OAuthClientSecretSource(provider.GetRequiredService<IOAuthClientRegistry>()));
        services.TryAddSingleton(provider => new SecretCleanup(
            provider.GetRequiredService<ProfileLayout>(),
            provider.GetRequiredService<ISecretStore>(),
            provider.GetServices<ISecretReferenceSource>(),
            provider.GetRequiredService<ILogger<SecretCleanup>>()));
        services.AddSingleton<IHostedService>(provider => new SecretCleanupService(
            provider.GetRequiredService<SecretCleanup>(),
            ProcessStartTime(),
            provider.GetRequiredService<ILogger<SecretCleanupService>>()));
        return services;
    }

    /// <summary>這個程序啟動的時間：之前建立的機密檔案都不屬於這次執行中進行的流程。</summary>
    private static DateTimeOffset ProcessStartTime()
    {
        using Process process = Process.GetCurrentProcess();
        return new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
    }
}
