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
using MailDesk.Desktop.Windows;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Reading.Safety;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Windows;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Reading;

/// <summary>把獨立閱讀視窗註冊進相依注入容器。</summary>
internal static class StandaloneReaderServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="StandaloneReaderWindows"/> 與它的 WPF 平台。每個視窗以主程序的同一組服務建立自己的閱讀區
    /// （固定顯示一個討論串）、確認服務、連結確認與退訂；閱讀頁取自同一個 <see cref="ReaderHost"/>（同一個使用者資料夾與政策）。
    /// 與閱讀窗格相同，容器中有邀請卡片的行事曆動作與提議新時間的對話框時一併使用。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有外殼、閱讀窗格（<c>AddReadingPane</c>）與閱讀主機（<c>AddReaderHost</c>）的服務、視窗的位置記憶（<c>AddSecondaryWindows</c>），以及主視窗。
    /// 退訂的結果以主視窗的短暫通知說明（這個視窗沒有短暫通知的區域）。
    /// </remarks>
    public static IServiceCollection AddStandaloneReader(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IStandaloneReaderPlatform>(provider => new WpfStandaloneReaderPlatform(provider));
        services.AddSingleton<StandaloneReaderWindows>();
        return services;
    }

    private sealed class WpfStandaloneReaderPlatform(IServiceProvider services) : IStandaloneReaderPlatform
    {

        public bool IsMainWindowVisible =>
            services.GetRequiredService<MainWindow>() is { IsVisible: true } main && main.WindowState != WindowState.Minimized;

        public IStandaloneReaderWindow Create(ThreadId thread, MessageId? fullContent)
        {
            var window = new StandaloneReaderWindow();

            // 信內尋找同時尋找原文與簡繁通用的正規化值；沒有簡繁通用（以範例資料啟動）時只尋找原文
            ISearchTextNormalizer? normalizer = services.GetService<ISearchTextNormalizer>();
            ReadingViewModel? reading = null;

            // 閱讀區與閱讀頁共用這個視窗的連結確認：退訂交給連結確認的網頁與 mailto: 也在這個視窗上確認
            LinkConfirmation? links = null;
            LinkConfirmation Links(ConfirmationService confirmations) => links ??= new LinkConfirmation(
                confirmations,
                services.GetRequiredService<IExternalLinkOpener>(),
                services.GetRequiredService<ITextClipboard>(),
                services.GetRequiredService<TrustedLinkDomains>(),
                services.GetRequiredService<IMailtoComposer>());

            // 與閱讀窗格相同的閱讀元件：邀請卡片的行事曆動作、提議新時間與郵件卡片的「退訂」；退訂另建一份，確認顯示在這個視窗上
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
                    unsubscribe: new UnsubscribeActions(
                        confirmations,
                        services.GetRequiredService<ToastService>(),
                        Links(confirmations),
                        services.GetService<IOneClickUnsubscriber>(),
                        services.GetService<IComposeLauncher>),
                    invites: services.GetService<IMessageInvites>(),
                    calendarNavigator: services.GetService<Presentation.Calendar.ICalendarOccurrenceNavigator>(),
                    inviteActions: services.GetService<IInviteCalendarActions>(),
                    proposalDialog: services.GetService<ICalendarProposalDialog>(),
                    accountStatus: services.GetRequiredService<SyncStatusViewModel>()),
                Links,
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

            services.GetRequiredService<SecondaryWindows>().Attach(window, WindowKinds.Reader);
            return window;
        }
    }
}
