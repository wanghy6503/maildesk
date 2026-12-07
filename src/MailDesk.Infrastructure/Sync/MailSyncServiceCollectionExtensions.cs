using MailDesk.Core.Accounts;
using MailDesk.Core.Restore;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Restore;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync.Outbound;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sync;

/// <summary>把帳號同步註冊進相依注入容器。</summary>
public static class MailSyncServiceCollectionExtensions
{
    /// <summary>
    /// 註冊同步的監督者（<see cref="MailSyncSupervisor"/>，也是 <see cref="IMailSyncService"/>，並登錄為主機服務：主機啟動時為每個啟用的帳號
    /// 啟動同步執行者，主機停止時停止它們）、同步執行者使用的元件、IMAP 的連線建立（<see cref="MailProtocolServiceCollectionExtensions.AddMailProtocols"/>）
    /// 與帳號連線設定的讀寫（已註冊其他實作時保留它），以及以作業系統取得的網路可用性。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存（<c>AddMailboxStorage</c>）、<see cref="IMailCredentialSource"/>（<c>AddOAuth</c>）與它需要的機密儲存，以及日誌。
    /// 資料庫必須在啟動主機之前移轉到最新版本：監督者在主機啟動時讀取帳號。還原後的暫停（<see cref="RestoreServiceCollectionExtensions.AddRestoreHold"/>）
    /// 一併登錄：暫停中監督者不啟動執行者，執行者也不送出郵件操作與寄出類工作。
    /// </remarks>
    public static IServiceCollection AddMailSync(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddRestoreHold();
        services.AddMailProtocols();
        services.TryAddSingleton<IAccountSettingsStore>(provider => new AccountSettingsStore(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<ILogger<AccountSettingsStore>>()));
        services.TryAddSingleton<INetworkAvailability>(_ => new SystemNetworkAvailability());
        services.TryAddSingleton<IImapSessionFactory>(provider => new ImapSessionFactory(provider.GetRequiredService<ImapConnector>()));
        services.TryAddSingleton(provider => new MailSyncDependencies
        {
            Settings = provider.GetRequiredService<IAccountSettingsStore>(),
            Credentials = provider.GetRequiredService<IMailCredentialSource>(),
            Sessions = provider.GetRequiredService<IImapSessionFactory>(),
            Writer = provider.GetRequiredService<IStorageWriter>(),
            Reader = provider.GetRequiredService<IStorageReader>(),
            Store = provider.GetRequiredService<MailStore>(),
            Operations = provider.GetRequiredService<OperationLog>(),
            Changes = provider.GetRequiredService<IChangeSetFeed>(),
            Outbound = [.. provider.GetServices<IOutboundWorkSource>()],
            Content = provider.GetRequiredService<ContentStore>(),
            ContentSources = [.. provider.GetServices<IContentReferenceSource>()],
            Time = provider.GetRequiredService<TimeProvider>(),
            Loggers = provider.GetRequiredService<ILoggerFactory>(),
            Network = provider.GetRequiredService<INetworkAvailability>(),
            RestoreHold = provider.GetRequiredService<IRestoreHold>(),
        });
        services.TryAddSingleton(provider =>
        {
            MailSyncDependencies dependencies = provider.GetRequiredService<MailSyncDependencies>();
            return new MailSyncSupervisor(
                dependencies.Reader,
                (account, publish) => new AccountSyncActor(account, dependencies, publish),
                dependencies.Network,
                dependencies.Time,
                provider.GetRequiredService<ILogger<MailSyncSupervisor>>(),
                dependencies.RestoreHold);
        });
        services.TryAddSingleton<IMailSyncService>(provider => provider.GetRequiredService<MailSyncSupervisor>());
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<MailSyncSupervisor>());
        return services;
    }
}
