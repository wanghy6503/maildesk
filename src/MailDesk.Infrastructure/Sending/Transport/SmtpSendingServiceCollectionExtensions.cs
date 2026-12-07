using MailDesk.Core.Accounts;
using MailDesk.Core.Restore;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.Infrastructure.Restore;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sending.Transport;

/// <summary>把 SMTP 傳輸與寄送工作者註冊進相依注入容器。</summary>
public static class SmtpSendingServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ISubmissionTransport"/>（<see cref="SmtpSubmissionTransport"/>）與 <see cref="SendingWorker"/>，
    /// 並把工作者登錄為主機服務：主機啟動時先復原提交中的寄送再開始提交，主機停止時等待正在提交的寄送。
    /// </summary>
    /// <remarks>
    /// 容器中必須已有寄送（<see cref="SendingServiceCollectionExtensions.AddSending"/>）、郵件儲存與內容檔案區、
    /// 帳號連線設定的讀寫（<see cref="IAccountSettingsStore"/>）與 <see cref="IMailCredentialSource"/>。
    /// 有同步的監督者時，工作者依帳號狀態擋住提交，並把用完重試的 SMTP 驗證失敗回報給它；沒有註冊網路可用性時使用作業系統的。
    /// 要在同步之後登錄：主機依登錄的反向順序停止，工作者因此先於同步停止。還原後的暫停一併登錄，暫停中工作者不開始任何提交。
    /// </remarks>
    public static IServiceCollection AddSmtpSending(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddRestoreHold();
        services.AddMailProtocols();
        services.TryAddSingleton<INetworkAvailability>(_ => new SystemNetworkAvailability());
        services.TryAddSingleton<ISubmissionTransport>(provider => new SmtpSubmissionTransport(
            provider.GetRequiredService<SmtpConnector>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<SmtpSubmissionTransport>>()));
        services.TryAddSingleton(provider =>
        {
            MailSyncSupervisor? supervisor = provider.GetService<MailSyncSupervisor>();
            return new SendingWorker(
                provider.GetRequiredService<SubmissionService>(),
                provider.GetRequiredService<SubmissionChangeNotifier>(),
                provider.GetRequiredService<ISubmissionTransport>(),
                provider.GetRequiredService<IAccountSettingsStore>(),
                provider.GetRequiredService<IStorageReader>(),
                provider.GetRequiredService<INetworkAvailability>(),
                provider.GetService<IMailSyncService>(),
                supervisor is null ? null : supervisor.OutgoingAuthenticationFailed,
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<ILogger<SendingWorker>>(),
                provider.GetRequiredService<IRestoreHold>());
        });
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<SendingWorker>());
        return services;
    }
}
