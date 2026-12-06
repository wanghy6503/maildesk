using System.Windows;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Agent;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Ai.Access;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Access;
using MailDesk.Presentation.Ai.Ask;
using MailDesk.Presentation.Ai.Proposals;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Ai.Ask;

/// <summary>把「詢問信箱」的介面註冊進相依注入容器。</summary>
internal static partial class AskMailboxInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="AskMailboxViewModel"/>（單一實例）。代理迴圈（基礎設施的 <c>AddAskMailbox</c>）不在容器中時
    /// （以範例資料啟動）解析為 <see langword="null"/>，導覽軌不顯示助手，命令說明不可用的原因。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有：AI 的設定、信箱存取政策（<c>AddMailboxAccess</c>）、提案的保存與確認介面（<c>AddAiProposals</c>、
    /// <c>AddAiProposalsInterface</c>）、寄件身分、帳號與資料夾樹、郵件操作的事實、工作脈絡與清單、獨立閱讀視窗、主題服務與介面執行緒的同步內容。
    /// 引用的討論串在郵件的工作區中開啟（找不到時在獨立閱讀視窗中開啟）；「設定存取範圍」以強制回應的對話框編輯助手的授權。
    /// </remarks>
    public static IServiceCollection AddAskMailboxInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider =>
        {
            if (provider.GetService<IAskMailboxAgent>() is not { } agent)
            {
                return null!;
            }

            ILogger<AskMailboxViewModel> logger = provider.GetRequiredService<ILogger<AskMailboxViewModel>>();
            Action<Exception> report = exception => AskMailboxWorkFailed(logger, exception);
            WorkspaceContext workspace = provider.GetRequiredService<WorkspaceContext>();
            StandaloneReaderWindows readers = provider.GetRequiredService<StandaloneReaderWindows>();
            ThemeService theme = provider.GetRequiredService<ThemeService>();
            var navigation = new AskMailboxNavigation(
                workspace,
                new ActivityNavigation(workspace, provider.GetRequiredService<ThreadListViewModel>()).ShowAsync,
                thread => readers.Open(thread));
            var cards = new AiProposalCardServices(
                provider.GetRequiredService<AiProposalExecutor>(),
                provider.GetRequiredService<WorkspaceOperationFacts>(),
                provider.GetRequiredService<TimeProvider>(),
                report);
            return new AskMailboxViewModel(new AskMailboxServices(
                agent,
                provider.GetRequiredService<IAiSettingsService>(),
                new MailboxGrantEditorServices(
                    provider.GetRequiredService<IMailboxAccessPolicy>(),
                    provider.GetRequiredService<IMailboxGrantDefaults>(),
                    provider.GetRequiredService<IMailboxDirectory>())
                {
                    ReportFailure = report,
                },
                provider.GetRequiredService<IAiProposalStore>(),
                cards,
                provider.GetRequiredService<AiProposalMemory>(),
                provider.GetRequiredService<IIdentityDirectory>(),
                workspace,
                provider.GetRequiredService<SynchronizationContext>())
            {
                Limits = provider.GetService<AskMailboxLimits>() ?? AskMailboxLimits.Default,
                OpenThread = thread => navigation.OpenAsync(thread, CancellationToken.None),
                ShowAccessEditor = editor => Task.FromResult(ShowAccessEditor(editor, theme)),
                OpenAiSettings = provider.GetService<IAiSettingsLauncher>() is { } settings ? () => settings.Open(AiSettingsPageIds.Providers) : null,
                ReportFailure = report,
            });
        });
        return services;
    }

    /// <summary>以強制回應的對話框編輯授權；擁有者是主視窗，關閉後焦點回到開啟它的按鈕。</summary>
    private static bool ShowAccessEditor(MailboxGrantEditorViewModel editor, ThemeService theme)
    {
        var window = new MailboxGrantWindow(editor);
        theme.Attach(window);
        Window? owner = Application.Current?.MainWindow;
        if (owner is { IsLoaded: true })
        {
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return window.ShowDialog() == true;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Work in the Ask mailbox assistant failed unexpectedly")]
    private static partial void AskMailboxWorkFailed(ILogger logger, Exception exception);
}
