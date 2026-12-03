using System.Runtime.Versioning;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Secrets;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Serilog;

namespace MailDesk.SyncCli;

/// <summary>
/// 命令列診斷的元件組合：與桌面程式相同的註冊方法（郵件儲存、DPAPI 機密、OAuth、同步、帳號的用例），
/// 只有兩處不同——不啟動主機（監督者與背景維護不自動執行，<c>sync</c> 命令自己啟動要同步的帳號），
/// 以及帳號的用例不在背景同步（新增帳號只寫入，同步由 <c>sync</c> 命令執行）。
/// </summary>
public static class SyncCliServices
{
    /// <summary>組合元件。呼叫端負責釋放傳回值，並在取用儲存之前以 <see cref="MigrationRunner.Migrate"/> 移轉資料庫。</summary>
    /// <param name="profile">設定檔目錄。</param>
    /// <param name="logger">日誌的去處；為 <see langword="null"/> 時不記錄。</param>
    /// <param name="protocolLog">協定紀錄；有的話所有 IMAP 與 SMTP 連線都寫入它。</param>
    /// <param name="configure">
    /// 在註冊之前先加入的服務：註冊方法以 TryAdd 加入的服務（時間、網路可用性、連線期限、瀏覽器、OAuth、同步的控制等）
    /// 因此以這裡的為準。只供測試替換元件。
    /// </param>
    [SupportedOSPlatform("windows")]
    public static ServiceProvider Build(ProfileLayout profile, Serilog.ILogger? logger, ProtocolLog? protocolLog, Action<IServiceCollection>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var services = new ServiceCollection();
        configure?.Invoke(services);
        services.AddLogging(builder =>
        {
            if (logger is not null)
            {
                builder.AddSerilog(logger);
            }
        });
        services.AddSingleton(profile);
        services.TryAddSingleton<ISecretStore>(provider => new DpapiSecretStore(profile, provider.GetRequiredService<ILogger<DpapiSecretStore>>()));
        if (protocolLog is not null)
        {
            services.AddSingleton(protocolLog);
        }

        services.TryAddSingleton<IMailSyncService>(new DetachedSyncService());
        services.AddMailboxStorage();
        services.AddOAuth();
        services.AddMailSync();
        services.AddAccountUseCases();
        return services.BuildServiceProvider();
    }

    /// <summary>
    /// 帳號的用例使用的同步控制：命令列的新增、停用與移除不在背景啟動或停止任何同步，同步只由 <c>sync</c> 命令執行。
    /// </summary>
    private sealed class DetachedSyncService : IMailSyncService
    {
        public IReadOnlyList<AccountSyncStatus> Statuses => [];

        public AccountSyncStatus? StatusOf(AccountId account) => null;

        public IDisposable Subscribe(Action<AccountSyncStatus> handler) => new Nothing();

        public Task StartAccountAsync(AccountId account, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAccountAsync(AccountId account, AccountStopReason reason, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void SyncNow(AccountId account)
        {
        }

        public void Retry(AccountId account)
        {
        }

        public void SettingsChanged(AccountId account)
        {
        }

        public void SystemResumed()
        {
        }

        private sealed class Nothing : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
