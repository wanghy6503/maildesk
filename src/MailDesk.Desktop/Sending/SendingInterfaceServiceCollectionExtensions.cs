using MailDesk.Core.Sending;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Sending;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Sending;

/// <summary>把寄送的介面（撰寫檢視的寄送處理、倒數通知與延後寄送的選擇器）註冊進相依注入容器。</summary>
internal static partial class SendingInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IComposeSendHandler"/>（<see cref="SendCoordinator"/>）與 <see cref="ISendLaterPresenter"/>。
    /// </summary>
    /// <remarks>
    /// 凍結（<c>AddSendFreezing</c>）與寄送的命令和讀取（<c>AddSending</c>）都在容器中時才能寄送；以範例資料啟動時它們不在，
    /// 寄送處理解析為 <see langword="null"/>，撰寫檢視的寄送不可用並說明原因。容器中必須另有設定、短暫通知、需要處理、
    /// 時間來源、介面執行緒的同步內容與開啟撰寫檢視的入口（<c>AddComposeInterface</c>）。
    /// </remarks>
    public static IServiceCollection AddSendingInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ISendLaterPresenter, SendLaterPresenter>();
        services.AddSingleton<IComposeSendHandler>(provider =>
        {
            if (provider.GetService<ISendFreezer>() is not { } freezer
                || provider.GetService<ISubmissionCommands>() is not { } commands
                || provider.GetService<ISubmissionReader>() is not { } reader)
            {
                return null!;
            }

            ILogger<SendCoordinator> logger = provider.GetRequiredService<ILogger<SendCoordinator>>();
            return new SendCoordinator(new SendingServices(
                freezer,
                commands,
                reader,
                provider.GetRequiredService<ISettingsStore>(),
                provider.GetRequiredService<ToastService>(),
                provider.GetService<TimeProvider>() ?? TimeProvider.System,
                provider.GetRequiredService<SynchronizationContext>(),
                provider.GetRequiredService<IComposeLauncher>)
            {
                Attention = provider.GetRequiredService<AttentionService>(),
                SendLater = provider.GetRequiredService<ISendLaterPresenter>(),
                ReportFailure = exception => SendingWorkFailed(logger, exception),
            });
        });
        return services;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A sending step in the interface failed unexpectedly")]
    private static partial void SendingWorkFailed(ILogger logger, Exception exception);
}
