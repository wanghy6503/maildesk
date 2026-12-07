using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Restore;
using MailDesk.Core.Sending;
using MailDesk.Desktop.SettingsCenter;
using MailDesk.Infrastructure.Restore;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Restore;
using MailDesk.Presentation.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Restore;

/// <summary>把還原核對註冊進相依注入容器。</summary>
internal static partial class RestoreReviewInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊還原後的暫停與還原核對的服務（<see cref="IRestoreHold"/>、<see cref="IRestoreReview"/>，需要處理中心也以它們取得
    /// 是否暫停與待核對的待寄數），以及設定中心「資料與維護」的「還原核對」頁（識別碼 <see cref="RestoreReviewPageViewModel.PageId"/>、順序 300）。
    /// 以範例資料啟動時沒有郵件資料庫，不登錄任何東西。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存、寄送的讀取與命令（<c>AddSending</c>）、草稿服務、開啟撰寫檢視的入口（<c>AddComposeInterface</c>）
    /// 與介面執行緒的同步內容；頁面第一次顯示時才取得它們。
    /// </remarks>
    public static IServiceCollection AddRestoreReviewInterface(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        if (options.SampleData)
        {
            return services;
        }

        services.AddRestoreReview();
        services.AddSettingsCenterPage<RestoreReviewPageViewModel, RestoreReviewPageView>(
            RestoreReviewPageViewModel.Descriptor,
            (provider, context) =>
            {
                ILogger<RestoreReviewPageViewModel> logger = provider.GetRequiredService<ILogger<RestoreReviewPageViewModel>>();
                return new RestoreReviewPageViewModel(
                    new RestoreReviewServices(
                        provider.GetRequiredService<IRestoreReview>(),
                        provider.GetRequiredService<ISubmissionReader>(),
                        provider.GetRequiredService<ISubmissionCommands>(),
                        provider.GetRequiredService<IDraftService>(),
                        provider.GetRequiredService<IComposeLauncher>,
                        new RestoreSendTimePresenter(),
                        provider.GetService<TimeProvider>() ?? TimeProvider.System,
                        provider.GetRequiredService<SynchronizationContext>())
                    {
                        ReportFailure = exception => RestoreReviewFailed(logger, exception),
                    },
                    context);
            });
        return services;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Reading the restore review or running one of its actions failed unexpectedly")]
    private static partial void RestoreReviewFailed(ILogger logger, Exception exception);
}
