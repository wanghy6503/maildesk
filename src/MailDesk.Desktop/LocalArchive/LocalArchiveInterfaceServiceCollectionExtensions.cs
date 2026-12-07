using MailDesk.Core.Content;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.RawMessage;
using MailDesk.Desktop.Reading.Files;
using MailDesk.Desktop.Shell;
using MailDesk.Desktop.Windows;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.LocalArchive;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.RawMessage;
using MailDesk.Presentation.Reading.Files;
using MailDesk.Presentation.Reading.Links;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.LocalArchive;

/// <summary>把原始郵件、EML 與本機封存的介面註冊進相依注入容器。</summary>
internal static class LocalArchiveInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊原始郵件的視窗、郵件檔的視窗與 <see cref="IMessageFileViewer"/>、檔案與目的地的對話框，
    /// 以及 <see cref="LocalArchiveCommands"/>（命令的執行與可用性）。
    /// </summary>
    /// <remarks>
    /// 本機封存的服務（<see cref="ILocalArchive"/>、<see cref="IMessageExport"/>、<see cref="IArchiveUpload"/>、
    /// <see cref="IMessageFiles"/>，由 <c>AddLocalArchive</c> 註冊）不在容器中時（以範例資料啟動），
    /// 上傳與檢視原始郵件說明不可用，其餘命令不做任何事，<see cref="IMessageFileViewer"/> 也解析為 <see langword="null"/>。
    /// 容器中必須另有外殼的清單、回饋服務、閱讀主機、主題與視窗的位置記憶（<c>AddSecondaryWindows</c>）。
    /// 命令由外殼以 <see cref="LocalArchiveCommands.StartAsync"/> 綁到登錄表。
    /// </remarks>
    public static IServiceCollection AddLocalArchiveInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IRawMessageWindows>(provider => new WpfRawMessageWindows(
            provider.GetRequiredService<ThemeService>(),
            provider.GetRequiredService<SecondaryWindows>(),
            provider.GetRequiredService<ILogger<WpfRawMessageWindows>>()));
        services.AddSingleton<IMessageFileWindows>(provider => new WpfMessageFileWindows(provider));
        services.AddSingleton<ILocalArchiveDialogs>(provider => new WpfLocalArchiveDialogs(provider.GetRequiredService<ThemeService>()));

        // 郵件檔的檢視：讀入與解析的服務不在容器中時（以範例資料啟動）解析為 null，開啟 EML 的命令因此說明不可用
        services.AddSingleton<IMessageFileViewer>(provider => provider.GetService<IMessageFiles>() is { } files
            ? new MessageFileViewer(files, provider.GetRequiredService<IMessageFileWindows>(), provider.GetRequiredService<NotificationBarService>())
            : null!);
        services.AddSingleton(provider =>
        {
            ILogger logger = provider.GetRequiredService<ILogger<LocalArchiveCommands>>();
            ThreadListViewModel list = provider.GetRequiredService<ThreadListViewModel>();
            return new LocalArchiveCommands(
                new LocalArchiveServices
                {
                    Archive = provider.GetService<ILocalArchive>(),
                    Export = provider.GetService<IMessageExport>(),
                    Upload = provider.GetService<IArchiveUpload>(),
                    Viewer = provider.GetService<IMessageFileViewer>(),
                    Content = provider.GetService<IMessageContentService>(),
                },
                provider.GetRequiredService<IThreadReader>(),
                provider.GetRequiredService<IMailboxDirectory>(),
                thread => list.Rows.FirstOrDefault(row => row.Id == thread)?.Summary.Account,
                provider.GetRequiredService<ILocalArchiveDialogs>(),
                provider.GetRequiredService<IRawMessageWindows>(),
                provider.GetRequiredService<NotificationBarService>(),
                provider.GetRequiredService<ToastService>(),
                provider.GetRequiredService<ConfirmationService>(),
                provider.GetService<ITextClipboard>(),
                provider.GetRequiredService<SynchronizationContext>(),
                exception => ShellLog.OperationFailed(logger, exception));
        });
        return services;
    }
}
