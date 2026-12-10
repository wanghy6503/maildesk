using MailDesk.Core.Accounts;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Calendar;
using MailDesk.Core.Contacts;
using MailDesk.Core.Conversion;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sending;
using MailDesk.Desktop.Folders;
using MailDesk.Desktop.SettingsCenter;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Compose.Management;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Launch;
using MailDesk.Presentation.Maintenance;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Status;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Accounts.Settings;

/// <summary>把設定中心的帳號頁與帳號狀態的四個動作註冊進相依注入容器。</summary>
internal static class AccountsSettingsServiceCollectionExtensions
{
    /// <summary>
    /// 不是範例資料時：設定中心「帳號與寄件身分」的帳號頁（識別碼 <see cref="AccountsSettingsPage.PageId"/>、順序 100）、
    /// 深連結（<see cref="AccountSettingsLink"/>）、主視窗與其他視窗的導覽，以及帳號狀態的動作（<see cref="AccountStatusActions"/>：
    /// 外殼的 <see cref="AccountCommands"/> 在按下時取得它，重新設定、重新登入、檢視憑證與說明因此接到實際的流程）。
    /// 以範例資料啟動時沒有帳號的用例，不登錄，四個動作維持說明還不能在這裡完成。
    /// </summary>
    /// <remarks>
    /// 不登錄任何主機服務：短暫通知與確認在建立時擷取介面執行緒的同步內容，所以都在按下或頁面建立時才取得。
    /// 容器中必須另有（不是範例資料時）：帳號的用例、帳號設定資料與連線設定的讀取、帳號目錄、同步狀態、移除帳號的流程、
    /// 帳號新增精靈、主視窗的操作（<see cref="ILaunchShell"/>）、資料夾管理的介面、介面執行緒的同步內容、<see cref="TimeProvider"/> 與日誌；
    /// 新郵件通知、中文顯示、智慧整理、寄件暫停、本機封存、寄件身分、AI 管理視窗與通訊錄、行事曆的同步是選用的。設定中心（<see cref="ISettingsCenterLauncher"/>）
    /// 在深連結時才取得，還沒有時以主視窗的短暫通知說明。
    /// </remarks>
    public static IServiceCollection AddAccountsSettings(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        if (options.SampleData)
        {
            return services;
        }

        services.AddSingleton<IAccountSettingsNavigation>(provider => new DesktopAccountSettingsNavigation(provider));

        // 漸進同意的服務還沒有時，按下「在瀏覽器中授權」說明需要更新的版本；之後以真正的服務取代這個登錄
        services.TryAddSingleton<ISyncAuthorization>(provider => provider.GetService<IOAuthScopeConsent>() is { } consent
            ? new OAuthSyncAuthorization(consent)
            : new UnavailableSyncAuthorization());
        services.AddSingleton(provider => new AccountSettingsLink(
            () => provider.GetService<ISettingsCenterLauncher>(),
            () => provider.GetRequiredService<ToastService>().Show(new Toast(AccountsSettingsStrings.Get("SettingsCenter.Unavailable")))));
        services.AddSingleton(provider => new AccountStatusActions(
            provider.GetRequiredService<IAccountSettingsNavigation>(),
            provider.GetRequiredService<AccountSettingsLink>(),
            Reporter(provider)));
        services.AddSettingsCenterPage<AccountsSettingsPage, AccountsSettingsPageView>(
            AccountsSettingsPage.Descriptor,
            (provider, context) => new AccountsSettingsPage(
                new AccountsSettingsServices
                {
                    Accounts = provider.GetRequiredService<IAccountUseCases>(),
                    Profiles = provider.GetRequiredService<IAccountProfiles>(),
                    Directory = provider.GetRequiredService<IMailboxDirectory>(),
                    ConnectionSettings = provider.GetRequiredService<IAccountSettingsStore>(),
                    Status = provider.GetRequiredService<SyncStatusViewModel>(),
                    Navigation = provider.GetRequiredService<IAccountSettingsNavigation>(),
                    Link = provider.GetRequiredService<AccountSettingsLink>(),
                    Removal = provider.GetRequiredService<AccountRemovalFlow>(),
                    Ui = provider.GetRequiredService<SynchronizationContext>(),
                    Time = provider.GetRequiredService<TimeProvider>(),
                    Conversion = provider.GetService<IDisplayConversion>(),
                    SmartTriage = provider.GetService<ISmartTriageSettings>(),
                    Notifications = provider.GetService<NotificationSettingsService>(),
                    Sending = provider.GetService<ISubmissionCommands>(),
                    SendingReader = provider.GetService<ISubmissionReader>(),
                    LocalArchive = provider.GetService<ILocalArchive>(),
                    Platform = provider.GetService<IAccountWizardPlatform>(),
                    ContactSync = provider.GetService<IContactSync>(),
                    CalendarSync = provider.GetService<ICalendarSync>(),
                    SyncAuthorization = provider.GetService<ISyncAuthorization>(),
                    ReportFailure = Reporter(provider),
                },
                context));
        return services;
    }

    private static Action<Exception> Reporter(IServiceProvider provider)
    {
        ILogger logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("MailDesk.Accounts.Settings");
        return exception => AccountsSettingsLog.ActionFailed(logger, exception);
    }
}

/// <summary>
/// 帳號頁要求的導覽：精靈與資料夾用途是主視窗的覆蓋層，所以先顯示主視窗（隱藏在系統匣或最小化時）；
/// 寄件身分與 AI 管理視窗是自己的視窗。服務在呼叫時才取得。只能在介面執行緒上使用。
/// </summary>
internal sealed class DesktopAccountSettingsNavigation(IServiceProvider provider) : IAccountSettingsNavigation
{
    public void AddAccount()
    {
        ILaunchShell launch = provider.GetRequiredService<ILaunchShell>();
        launch.BringMainWindowToFront();
        launch.OpenAccountWizard();
    }

    public async Task ReconfigureAsync(AccountId account)
    {
        IReadOnlyList<AccountProfile> profiles = await provider.GetRequiredService<IAccountProfiles>().ListAsync(CancellationToken.None);
        if (profiles.FirstOrDefault(profile => profile.Id == account) is not { IsLocalArchive: false } target)
        {
            return;
        }

        AccountSettingsReadResult read = await provider.GetRequiredService<IAccountSettingsStore>().ReadAsync(account, CancellationToken.None);
        provider.GetRequiredService<ILaunchShell>().BringMainWindowToFront();
        provider.GetRequiredService<AccountWizardViewModel>().OpenForReconfigure(
            new AccountReconfiguration(account, target.Address, target.DisplayName, read.IsLoaded ? read.Settings : null));
    }

    public void OpenIdentities(AccountId account) =>
        provider.GetService<IComposeManagementLauncher>()?.Open(ComposeManagementPage.Identities, account);

    public void AssignFolderRole(AccountId account, FolderId folder)
    {
        if (provider.GetService<FolderManagementShell>()?.Bindings is not { } bindings)
        {
            return;
        }

        provider.GetRequiredService<ILaunchShell>().BringMainWindowToFront();
        bindings.Run(FolderCommandKind.AssignRole, FolderTarget.ForCollection(account, folder));
    }

    public void OpenSmartTriageSettings() =>
        provider.GetService<IAiSettingsLauncher>()?.Open(AiSettingsPageIds.SmartTriage);
}

/// <summary>
/// 以 OAuth 的漸進同意取得通訊錄或行事曆的授權範圍：在系統瀏覽器中要求（授權網址交給區段，瀏覽器沒有開啟時可以複製），
/// 結果對應到區段的分類。
/// </summary>
internal sealed class OAuthSyncAuthorization(IOAuthScopeConsent consent) : ISyncAuthorization
{
    public async Task<SyncAuthorizationOutcome> RequestAsync(
        AccountId account,
        SyncAuthorizationScope scope,
        Action<OAuthAuthorizationStarted>? authorizationStarted,
        CancellationToken cancellationToken)
    {
        OAuthScopeKind kind = scope == SyncAuthorizationScope.Calendar ? OAuthScopeKind.Calendar : OAuthScopeKind.Contacts;
        OAuthConsentResult result = await consent.RequestAsync(account, kind, authorizationStarted, cancellationToken);
        return result.Outcome switch
        {
            OAuthConsentOutcome.Granted => SyncAuthorizationOutcome.Granted,
            OAuthConsentOutcome.Cancelled => SyncAuthorizationOutcome.Cancelled,
            OAuthConsentOutcome.TimedOut => SyncAuthorizationOutcome.TimedOut,
            OAuthConsentOutcome.WrongAccount => SyncAuthorizationOutcome.WrongAccount,
            OAuthConsentOutcome.NotSupported => SyncAuthorizationOutcome.NotSupported,
            _ => SyncAuthorizationOutcome.Failed,
        };
    }
}

/// <summary>沒有登錄漸進同意的服務時（範例資料與測試的組合）的授權：一律回報不支援（說明這個版本還不能取得授權），不開啟瀏覽器。</summary>
internal sealed class UnavailableSyncAuthorization : ISyncAuthorization
{
    public Task<SyncAuthorizationOutcome> RequestAsync(
        AccountId account,
        SyncAuthorizationScope scope,
        Action<OAuthAuthorizationStarted>? authorizationStarted,
        CancellationToken cancellationToken) =>
        Task.FromResult(SyncAuthorizationOutcome.NotSupported);
}

internal static partial class AccountsSettingsLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "An action on the accounts settings page failed unexpectedly")]
    public static partial void ActionFailed(ILogger logger, Exception exception);
}
