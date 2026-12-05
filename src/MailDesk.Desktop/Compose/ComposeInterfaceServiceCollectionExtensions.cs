using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.DesignSystem.Theming;
using MailDesk.Presentation.Compose;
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
    /// <see cref="ISignatureSource"/> 與 <see cref="IComposeSendHandler"/> 是選用的：沒有時切換身分不插入簽名、寄送不可用。
    /// 容器中必須另有外殼的工作脈絡、設定、主題、短暫通知、確認服務、編輯器主機（<c>AddComposeEditorHost</c>）與時間來源。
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
                    Toasts = provider.GetRequiredService<ToastService>(),
                    ReportFailure = exception => ComposeShellLog.ComposeWorkFailed(logger, exception),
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
                logger);
        });
        services.AddSingleton<IComposeLauncher>(provider => provider.GetRequiredService<ComposeShell>().Launcher);
        return services;
    }
}
