using MailDesk.Core.Accounts;
using MailDesk.Core.Calendar;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Maintenance;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Status;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.WebView.Tests.Accessibility;

/// <summary>
/// 帳號設定的通訊錄與行事曆區段需要的同步服務的替身：開啟的結果固定（通訊錄找不到服務、行事曆需要確認主機），
/// 讓輸入網址與主機確認的控制項都顯示出來，供稽核與截斷的檢查。不連線。
/// </summary>
internal static class SyncSectionStubs
{
    /// <summary>以容器中的服務與這裡的替身建立帳號頁，選取第一個帳號並開啟兩個區段（都停在需要使用者動作的狀態）。</summary>
    public static async Task<AccountsSettingsPage> OpenAccountsPageAsync(IServiceProvider provider)
    {
        var page = new AccountsSettingsPage(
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
                Sending = provider.GetService<ISubmissionCommands>(),
                ContactSync = new ContactSyncStub(),
                CalendarSync = new CalendarSyncStub(),
            },
            new SettingsCenterPageContext(() => null, (_, _) => { }, CancellationToken.None));
        await page.LoadAsync();
        page.Selected = page.Accounts[0];
        AccountDetailViewModel detail = page.Detail!;
        await detail.ContactSync!.CurrentWork;
        await detail.CalendarSync!.CurrentWork;
        detail.ContactSync.Enabled = true;
        await detail.ContactSync.CurrentWork;
        detail.CalendarSync.Enabled = true;
        await detail.CalendarSync.CurrentWork;
        return page;
    }

    private sealed class ContactSyncStub : IContactSync
    {
        public IReadOnlyList<ContactSyncStatus> Statuses => [];

        public event EventHandler? ProblemsChanged
        {
            add { }
            remove { }
        }

        public ContactSyncStatus? StatusOf(AccountId account) => null;

        public IDisposable Subscribe(Action<ContactSyncStatus> handler) => new Nothing();

        public Task<ContactSyncSettings?> GetSettingsAsync(AccountId account, CancellationToken cancellationToken = default) =>
            Task.FromResult<ContactSyncSettings?>(ContactSyncSettings.Off);

        public Task<ContactSyncEnableResult> EnableAsync(AccountId account, ContactSyncEnableRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ContactSyncEnableResult(ContactSyncEnableOutcome.Failed) { Failure = ContactSyncFailure.ServiceNotFound });

        public Task<ContactSyncDisableImpact> GetDisableImpactAsync(AccountId account, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ContactSyncDisableImpact(0, 0));

        public Task DisableAsync(AccountId account, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void SyncNow(AccountId account)
        {
        }

        public void ContactsViewOpened()
        {
        }

        public void SystemResumed()
        {
        }

        public void AcknowledgeRemovedAddressBooks(AccountId account)
        {
        }

        public Task<IReadOnlyList<ContactChangeProblem>> GetProblemsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ContactChangeProblem>>([]);

        public Task<bool> RetryAsync(ContactChangeId change, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<bool> DiscardAsync(ContactChangeId change, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<ContactId?> RecreateOnThisComputerAsync(ContactChangeId change, CancellationToken cancellationToken = default) =>
            Task.FromResult<ContactId?>(null);
    }

    private sealed class CalendarSyncStub : ICalendarSync
    {
        public event EventHandler? StatusChanged
        {
            add { }
            remove { }
        }

        public Task<bool> IsEnabledAsync(AccountId account, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<CalendarEnableResult> EnableAsync(AccountId account, Uri? userUrl, string? confirmedHost, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CalendarEnableResult(CalendarEnableOutcome.HostConfirmationRequired) { Host = "caldav.example.net" });

        public Task<CalendarDisableImpact> GetDisableImpactAsync(AccountId account, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CalendarDisableImpact(0, 0, 0));

        public Task DisableAsync(AccountId account, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void SyncNow(AccountId? account = null)
        {
        }

        public void ViewOpened()
        {
        }

        public void CalendarMailArrived(AccountId account)
        {
        }

        public void ConnectivityRestored()
        {
        }

        public IReadOnlyList<CalendarSyncStatus> GetStatuses() => [];
    }

    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
