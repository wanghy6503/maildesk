using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Compose;
using MailDesk.Core.Ai.Custom;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Core.Compose.Templates;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Ai;
using MailDesk.Desktop.Windows;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Compose;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Management;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Compose;

/// <summary>把撰寫介面註冊進相依注入容器。</summary>
internal static class ComposeInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ComposeShell"/> 與 <see cref="IComposeLauncher"/>（它的開啟入口）。
    /// </summary>
    /// <remarks>
    /// 草稿服務、寄件身分與收件者的自動完成都在容器中時才能撰寫；以範例資料啟動時它們不在，開啟一律失敗而撰寫命令不可用。
    /// <see cref="ISignatureSource"/> 與 <see cref="IComposeSendHandler"/> 是選用的：沒有時切換身分不插入簽名、寄送不可用；簽名與範本的管理、
    /// 身分的管理與管理介面（<see cref="IComposeManagementLauncher"/>）也是選用的：沒有時簽名選單、插入範本與管理的選單項目不提供。
    /// 容器中必須另有外殼的工作脈絡、設定、主題、短暫通知、確認服務、編輯器主機（<c>AddComposeEditorHost</c>）、視窗的位置記憶（<c>AddSecondaryWindows</c>）與時間來源。
    /// AI 撰寫助手需要 AI 的可用性規則（<c>AddAiInterface</c>）；撰寫助手的服務（基礎設施的 <c>AddAiComposeAssistant</c>）不在容器中時，
    /// 撰寫檢視的 AI 選單與面板說明尚未設定 AI。自訂動作的服務（基礎設施的 <c>AddAiCustomActions</c>）與 AI 的設定都在容器中時，
    /// AI 選單列出適用於草稿的自訂動作；沒有時不列出。compose.ai.* 命令登錄為需要 AI 已設定。
    /// </remarks>
    public static IServiceCollection AddComposeInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider =>
        {
            ILogger<ComposeShell> logger = provider.GetRequiredService<ILogger<ComposeShell>>();
            ComposeServices? compose = provider.GetService<IDraftService>() is { } drafts
                && provider.GetService<IIdentityDirectory>() is { } identities
                && provider.GetService<IRecipientSuggestions>() is { } suggestions
                ? new ComposeServices(
                    drafts,
                    identities,
                    suggestions,
                    provider.GetService<TimeProvider>() ?? TimeProvider.System,
                    provider.GetRequiredService<SynchronizationContext>())
                {
                    Signatures = provider.GetService<ISignatureSource>(),
                    SignatureLibrary = provider.GetService<ISignatureLibrary>(),
                    Templates = provider.GetService<ITemplateLibrary>(),
                    IdentityManager = provider.GetService<IIdentityManager>(),
                    Toasts = provider.GetRequiredService<ToastService>(),
                    ReportFailure = exception => ComposeShellLog.ComposeWorkFailed(logger, exception),
                    Threads = provider.GetService<IThreadReader>(),
                    Groups = provider.GetService<IContactGroupDirectory>(),
                    Ai = provider.GetService<IAiAvailability>() is { } availability
                        ? new AiComposeServices(provider.GetService<IAiComposeAssistant>(), availability)
                        {
                            CustomActions = provider.GetService<IAiCustomActionService>(),
                            Settings = provider.GetService<IAiSettingsService>(),
                        }
                        : null,
                }
                : null;
            return new ComposeShell(
                compose,
                provider.GetRequiredService<WorkspaceContext>(),
                provider.GetRequiredService<ISettingsStore>(),
                provider.GetRequiredService<ComposeEditorHost>(),
                provider.GetRequiredService<ThemeService>(),
                compose is null ? null : provider.GetService<IThreadReader>(),
                compose?.Identities,
                provider.GetService<IComposeSendHandler>(),
                provider.GetRequiredService<ToastService>(),
                provider.GetRequiredService<ConfirmationService>(),
                logger)
            {
                Management = compose is null ? null : provider.GetService<IComposeManagementLauncher>(),
                SecondaryWindows = provider.GetRequiredService<SecondaryWindows>(),
            };
        });
        services.AddSingleton<IComposeLauncher>(provider => provider.GetRequiredService<ComposeShell>().Launcher);
        services.AddAiCommandRequirement(CommandIds.ComposeAiAssistant, CommandIds.ComposeAiDraft, CommandIds.ComposeAiRewrite, CommandIds.ComposeAiSubject);
        return services;
    }
}
