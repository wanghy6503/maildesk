using System.Windows;
using MailDesk.Core.Content;
using MailDesk.Core.Conversion;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Core.Search;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.ActivityDetails;
using MailDesk.Desktop.Operations;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Reading;

/// <summary>把獨立閱讀視窗註冊進相依注入容器。</summary>
internal static class StandaloneReaderServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="StandaloneReaderWindows"/> 與它的 WPF 平台。每個視窗以主程序的同一組服務建立自己的閱讀區
    /// （固定顯示一個討論串）、確認服務與連結確認；閱讀頁取自同一個 <see cref="ReaderHost"/>（同一個使用者資料夾與政策）。
    /// </summary>
    /// <remarks>容器中必須另有外殼、閱讀窗格（<c>AddReadingPane</c>）與閱讀主機（<c>AddReaderHost</c>）的服務，以及主視窗。</remarks>
    public static IServiceCollection AddStandaloneReader(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IStandaloneReaderPlatform>(provider => new WpfStandaloneReaderPlatform(provider));
        services.AddSingleton<StandaloneReaderWindows>();
        return services;
    }

    private sealed class WpfStandaloneReaderPlatform(IServiceProvider services) : IStandaloneReaderPlatform
    {
        /// <summary>與視窗的 XAML 一致的最小尺寸；還原位置時用來限制大小。</summary>
        private const double MinWidth = 480;

        private const double MinHeight = 360;

        public bool IsMainWindowVisible =>
            services.GetRequiredService<MainWindow>() is { IsVisible: true } main && main.WindowState != WindowState.Minimized;

        public IStandaloneReaderWindow Create(ThreadId thread, MessageId? fullContent)
        {
            var window = new StandaloneReaderWindow();

            // 信內尋找同時尋找原文與簡繁通用的正規化值；沒有簡繁通用（以範例資料啟動）時只尋找原文
            ISearchTextNormalizer? normalizer = services.GetService<ISearchTextNormalizer>();
            ReadingViewModel? reading = null;
            window.Attach(
                thread,
                confirmations => reading = new ReadingViewModel(
                    services.GetRequiredService<WorkspaceContext>(),
                    services.GetRequiredService<ThreadListViewModel>(),
                    services.GetRequiredService<IThreadReader>(),
                    services.GetRequiredService<IMailboxDirectory>(),
                    services.GetRequiredService<IMessageBodySource>(),
                    services.GetRequiredService<IMessageRenderer>(),
                    services.GetRequiredService<IThreadContentWatcher>(),
                    services.GetRequiredService<IRemoteContentAllowList>(),
                    confirmations,
                    services.GetRequiredService<IAttachmentFiles>(),
                    services.GetRequiredService<TimeProvider>(),
                    services.GetRequiredService<SynchronizationContext>(),
                    services.GetService<IMessageContentService>(),
                    thread,
                    services.GetService<IDisplayConversion>(),
                    services.GetService<IMessageTextSource>(),
                    services.GetService<ITextClipboard>(),
                    invites: services.GetService<IMessageInvites>()),
                confirmations => new LinkConfirmation(
                    confirmations,
                    services.GetRequiredService<IExternalLinkOpener>(),
                    services.GetRequiredService<ITextClipboard>(),
                    services.GetRequiredService<TrustedLinkDomains>(),
                    services.GetRequiredService<IMailtoComposer>()),
                reading => services.GetRequiredService<MailOperationsShell>().CreateAutoMarkRead(reading),
                reading => services.GetRequiredService<ActivityShell>().CreateStandaloneNotice(reading, CancellationToken.None),
                services.GetRequiredService<ReaderHost>(),
                services.GetRequiredService<ThemeService>(),
                services.GetRequiredService<CommandRegistry>(),
                services.GetRequiredService<ShortcutService>(),
                ShellStrings.Table["AppName"],
                services.GetRequiredService<ILoggerFactory>(),
                normalizer is null ? null : text => normalizer.QueryValues(text));
            Printing.PrintingServiceCollectionExtensions.AttachPrinting(window, reading!, services);
            Preview.AttachmentPreviewServiceCollectionExtensions.AttachPreview(reading!, services);
            if (fullContent is { } message)
            {
                window.ShowFullContent(message);
            }

            return window;
        }

        public StandaloneReaderScreen Screen() => new(
            ScreenWorkAreas.Current(),
            ScreenWorkAreas.PrimaryWorkArea(),
            MinWidth,
            MinHeight,
            LayoutTokens.Get("Md.Layout.TitleBarHeight"));
    }
}
