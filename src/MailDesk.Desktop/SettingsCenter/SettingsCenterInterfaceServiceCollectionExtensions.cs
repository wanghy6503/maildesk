using System.IO;
using System.Reflection;
using MailDesk.Core.Ai;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Core.Rules;
using MailDesk.Core.Settings;
using MailDesk.Core.Updates;
using MailDesk.Desktop.Conversion;
using MailDesk.Desktop.Integration;
using MailDesk.Desktop.Operations;
using MailDesk.Desktop.Snooze;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose.Management;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Settings.Pages;
using MailDesk.Presentation.Shell;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Tray;
using MailDesk.Presentation.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.SettingsCenter;

/// <summary>把設定中心的視窗與它內建的頁面註冊進相依注入容器。</summary>
internal static class SettingsCenterInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ISettingsCenterLauncher"/>（範例資料也註冊：「設定」命令一律可用）、介面語言的擁有者（<see cref="LanguageSettings"/>）
    /// 與設定中心內建的頁面：一般的「語言」、外觀與版面的「外觀」、閱讀與中文顯示的「閱讀」與「中文顯示」、撰寫與寄送、
    /// 通知與提醒的「稍後處理」、快捷鍵、規則、AI 與關於。以範例資料啟動時頁面照常登錄，不能使用的項目在頁面上顯示為停用並說明。
    /// 其他功能的頁面由各自的註冊方法以 <c>AddSettingsCenterPage</c> 加入；開啟設定中心時才列舉。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有外殼的服務（外觀與版面、快捷鍵、命令登錄表、郵件操作、稍後處理與台灣繁體顯示的介面、信任的連結網域、
    /// 遠端內容的放行清單、帳號的清單）、設定檔目錄、主題服務、視窗的位置記憶（<c>AddSecondaryWindows</c>）與日誌；
    /// 規則、AI、寄件身分與管理視窗有登錄時才使用。這些服務都在頁面第一次顯示時才取得。
    /// </remarks>
    public static IServiceCollection AddSettingsCenter(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        services.AddSingleton(provider => new SettingsCenterShell(provider, provider.GetRequiredService<ILogger<SettingsCenterShell>>()));
        services.AddSingleton<ISettingsCenterLauncher>(provider => provider.GetRequiredService<SettingsCenterShell>());
        services.TryAddSingleton(provider => new LanguageSettings(provider.GetRequiredService<ISettingsStore>()));

        services.AddSettingsCenterPage<LanguagePage, LanguagePageView>(
            LanguagePage.Descriptor,
            (provider, _) => new LanguagePage(
                provider.GetRequiredService<LanguageSettings>(),
                provider.GetService<IApplicationRestart>(),
                provider.GetRequiredService<SynchronizationContext>(),
                Reporter(provider)));
        services.AddSettingsCenterPage<AppearancePage, AppearancePageView>(
            AppearancePage.Descriptor,
            (provider, _) => new AppearancePage(
                provider.GetRequiredService<AppearanceController>(),
                provider.GetRequiredService<ShellViewModel>(),
                provider.GetRequiredService<MailOperationsShell>().QuickActions,
                provider.GetRequiredService<SynchronizationContext>(),
                Reporter(provider)));
        services.AddSettingsCenterPage<ReadingPage, ReadingPageView>(
            ReadingPage.Descriptor,
            (provider, _) => new ReadingPage(
                provider.GetRequiredService<MailOperationsShell>().AutoMarkRead,
                provider.GetService<IRemoteContentAllowList>() as IRemoteContentAllowListEntries,
                provider.GetRequiredService<TrustedLinkDomains>(),
                provider.GetRequiredService<SynchronizationContext>(),
                Reporter(provider)));
        services.AddSettingsCenterPage<ChineseDisplayPage, ChineseDisplayPageView>(
            ChineseDisplayPage.Descriptor,
            (provider, _) => new ChineseDisplayPage(provider.GetRequiredService<ChineseDisplayShell>().Settings));

        // 範例資料沒有寄件身分的儲存，管理視窗無法建立，所以不取得它
        services.AddSettingsCenterPage<ComposePage, ComposePageView>(
            ComposePage.Descriptor,
            (provider, context) => new ComposePage(
                provider.GetRequiredService<ISettingsStore>(),
                provider.GetService<IIdentityDirectory>(),
                options.SampleData ? null : provider.GetService<IComposeManagementLauncher>(),
                context,
                Reporter(provider)));
        services.AddSettingsCenterPage<SnoozePage, SnoozePageView>(
            SnoozePage.Descriptor,
            (provider, _) => new SnoozePage(provider.GetRequiredService<SnoozeShell>().Service, Reporter(provider)));
        services.AddSettingsCenterPage<ShortcutsPage, ShortcutsPageView>(
            ShortcutsPage.Descriptor,
            (provider, _) => new ShortcutsPage(
                provider.GetRequiredService<ShortcutService>(),
                provider.GetRequiredService<CommandRegistry>(),
                Reporter(provider)));
        services.AddSettingsCenterPage<RulesPage, RulesPageView>(
            RulesPage.Descriptor,
            (provider, context) => new RulesPage(
                provider.GetService<IMailRules>(),
                provider.GetRequiredService<IMailboxDirectory>(),
                provider.GetService<IRulesLauncher>(),
                provider.GetRequiredService<SynchronizationContext>(),
                context,
                Reporter(provider)));
        services.AddSettingsCenterPage<AiPage, AiPageView>(
            AiPage.Descriptor,
            (provider, context) => new AiPage(
                provider.GetService<IAiSettingsService>(),
                provider.GetService<IAiGateway>(),
                provider.GetService<IAiSettingsLauncher>(),
                provider.GetRequiredService<SynchronizationContext>(),
                context,
                Reporter(provider)));
        services.AddSettingsCenterPage<AboutPage, AboutPageView>(
            AboutPage.Descriptor,
            (provider, _) => new AboutPage(
                new AboutInfo(
                    typeof(SettingsCenterShell).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown",
                    provider.GetRequiredService<ProfileLayout>().Root,
                    Path.Combine(AppContext.BaseDirectory, "LICENSE"),
                    Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY_NOTICES.md"),
                    File.Exists,
                    ShellLauncher.Open),
                Updates(provider),
                provider.GetRequiredService<SynchronizationContext>(),
                Reporter(provider)));
        return services;
    }

    /// <summary>
    /// 「關於」頁上更新的部分。更新來源未設定時傳回 <see langword="null"/>，頁面因此只說明這份建置不檢查更新。
    /// 下載完成後走應用程式共同的結束流程重新啟動。
    /// </summary>
    private static AboutUpdates? Updates(IServiceProvider provider)
    {
        if (provider.GetService<IUpdateService>() is not { IsAvailable: true } updates)
        {
            return null;
        }

        IApplicationShutdown shutdown = provider.GetRequiredService<IApplicationShutdown>();
        return new AboutUpdates(
            updates,
            provider.GetRequiredService<UpdatePreferences>(),
            async () =>
            {
                if (updates.Status.State == UpdateState.UpdateAvailable)
                {
                    await updates.DownloadAsync(CancellationToken.None).ConfigureAwait(true);
                }

                if (updates.ApplyAndRestart())
                {
                    shutdown.BeginExit();
                }
            },
            provider.GetService<TimeProvider>() ?? TimeProvider.System);
    }

    private static Action<Exception> Reporter(IServiceProvider provider)
    {
        ILogger logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("MailDesk.SettingsCenter");
        return exception => SettingsCenterLog.PageFailed(logger, exception);
    }
}
