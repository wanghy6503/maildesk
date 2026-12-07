using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Desktop.SettingsCenter;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Maintenance;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Status;
using MailDesk.WebView.Tests.WebRegion;

namespace MailDesk.WebView.Tests.AccountsSettings;

/// <summary>
/// 設定中心帳號頁的檢視在產品的資源下建立並繫結到頁面（不顯示任何視窗）：清單的列有可讀的自動化名稱與深連結的項目識別碼，
/// 可以搜尋的項目都有標示，上移與下移可以用 UI Automation 叫用。
/// </summary>
public sealed class AccountsSettingsViewTests
{
    private static readonly AccountId Work = new(1);
    private static readonly AccountId Archive = new(2);
    private static readonly AccountId Personal = new(3);

    [Fact]
    public async Task The_page_lists_the_accounts_with_readable_names_and_deep_link_targets()
    {
        await InChineseAsync(async () =>
        {
            var accounts = new StubAccounts();
            using var page = new AccountsSettingsPage(Services(accounts), Context());
            await page.LoadAsync();

            FrameworkElement view = Create("MailDesk.Desktop.Accounts.Settings.AccountsSettingsPageView");
            view.DataContext = page;
            Layout(view, 900);

            ListBoxItem[] rows = [.. Descendants(view).OfType<ListBoxItem>()];
            Assert.Equal(3, rows.Length);
            Assert.Equal("工作，me@example.com，等待連線", AutomationProperties.GetName(rows[0]));
            Assert.Equal("account-1", SettingsCenter.GetItemId(rows[0]));
            Assert.Equal("account-3", SettingsCenter.GetItemId(rows[1]));
            Assert.Equal("account-2", SettingsCenter.GetItemId(rows[2]));

            string[] items = [.. Descendants(view).Select(SettingsCenter.GetItemId).OfType<string>()];
            foreach (string item in new[] { "accountList", "addAccount", "name", "color", "notifications", "folders", "identities", "enabled", "connection", "remove" })
            {
                Assert.Contains(item, items);
            }
        });
    }

    [Fact]
    public async Task Moving_an_account_can_be_invoked_through_ui_automation()
    {
        await InChineseAsync(async () =>
        {
            var accounts = new StubAccounts();
            using var page = new AccountsSettingsPage(Services(accounts), Context());
            await page.LoadAsync();

            FrameworkElement view = Create("MailDesk.Desktop.Accounts.Settings.AccountsSettingsPageView");
            view.DataContext = page;
            Layout(view, 900);

            Button moveDown = Descendants(view).OfType<Button>().First(button => AutomationProperties.GetName(button) == "下移 工作");
            var invoke = (IInvokeProvider)new ButtonAutomationPeer(moveDown).GetPattern(PatternInterface.Invoke)!;
            invoke.Invoke();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            await page.CurrentWork;

            Assert.Equal([Personal, Work, Archive], accounts.LastOrder);
            Assert.Equal([Personal, Work, Archive], page.Accounts.Select(row => row.Id));
        });
    }

    [Fact]
    public async Task The_password_field_follows_the_selected_account_and_does_not_carry_a_password_over()
    {
        await InChineseAsync(async () =>
        {
            using var page = new AccountsSettingsPage(Services(new StubAccounts()), Context());
            await page.LoadAsync();

            FrameworkElement view = Create("MailDesk.Desktop.Accounts.Settings.AccountsSettingsPageView");
            view.DataContext = page;
            Layout(view, 900);

            AccountSignInViewModel first = page.Detail!.SignIn;
            Assert.Same(view, first.PasswordInput);
            PasswordBox password = Descendants(view).OfType<PasswordBox>().Single();
            password.Password = "fictional-password";
            Assert.True(first.HasPassword);

            page.Selected = page.Accounts[1];
            Layout(view, 900);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);

            Assert.Null(first.PasswordInput);
            Assert.Same(view, page.Detail!.SignIn.PasswordInput);
            Assert.Same(password, Descendants(view).OfType<PasswordBox>().Single());
            Assert.Equal(string.Empty, password.Password);
            Assert.False(page.Detail.SignIn.HasPassword);
        });
    }

    private static AccountsSettingsServices Services(StubAccounts accounts) => new()
    {
        Accounts = accounts,
        Profiles = accounts,
        Directory = accounts,
        ConnectionSettings = new StubConnectionSettings(),
        Status = new SyncStatusViewModel(null, new StatusBarService(), new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher)),
        Navigation = new StubNavigation(),
        Link = new AccountSettingsLink(() => null, () => { }),
        Removal = new AccountRemovalFlow(new StubRemoval()),
        Ui = new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher),
        Time = TimeProvider.System,
        Notifications = new MailDesk.Presentation.Notifications.NotificationSettingsService(new MemorySettingsStore()),
    };

    private static SettingsCenterPageContext Context() => new(() => null, (_, _) => { }, CancellationToken.None);

    private static Task InChineseAsync(Func<Task> action) => RegionApp.InvokeAsync(async _ =>
    {
        CultureInfo original = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-TW");
        try
        {
            await action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    });

    private static FrameworkElement Create(string name) =>
        (FrameworkElement)Activator.CreateInstance(typeof(MailDesk.Desktop.Reading.ReaderHost).Assembly.GetType(name, throwOnError: true)!)!;

    private static void Layout(FrameworkElement view, double width)
    {
        view.Measure(new Size(width, 4000));
        view.Arrange(new Rect(0, 0, width, 4000));
        view.UpdateLayout();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (DependencyObject descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>兩個帳號（一般帳號與本機封存）；排列順序的寫入改變清單並通知帳號目錄。</summary>
    private sealed class StubAccounts : IAccountUseCases, IAccountProfiles, IMailboxDirectory
    {
        private List<AccountProfile> _profiles =
        [
            new(Work, "工作", "me@example.com", 1, IsLocalArchive: false, Enabled: true, SendingPaused: false),
            new(Personal, "個人", "me@example.org", 2, IsLocalArchive: false, Enabled: true, SendingPaused: false),
            new(Archive, "本機封存", string.Empty, 4, IsLocalArchive: true, Enabled: true, SendingPaused: false),
        ];

        public event EventHandler? Changed;

        public IReadOnlyList<AccountId>? LastOrder { get; private set; }

        public Task<IReadOnlyList<AccountProfile>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AccountProfile>>([.. _profiles]);

        public ValueTask<MailboxDirectory> GetAsync(CancellationToken cancellationToken) => ValueTask.FromResult(new MailboxDirectory(
            [
                .. _profiles.Select(profile => new AccountFolders(
                    new Account(profile.Id, profile.DisplayName, profile.Address, profile.IdentityColor) { IsLocalArchive = profile.IsLocalArchive },
                    [new MailFolder(new FolderId(profile.Id.Value * 10), "Sent", FolderRole.Sent, false, default, [])])),
            ],
            new Dictionary<MailboxViewKind, FolderCounts>()));

        public Task ReorderAsync(IReadOnlyList<AccountId> order, CancellationToken cancellationToken = default)
        {
            LastOrder = [.. order];
            _profiles = [.. order.Select(id => _profiles.Single(profile => profile.Id == id))];
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public Task<bool> RenameAsync(AccountId account, string displayName, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> SetIdentityColorAsync(AccountId account, int identityColor, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AccountSetupResult> AddPasswordAccountAsync(PasswordAccountRequest request, string password, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AccountSetupResult> AddOAuthAccountAsync(OAuthAccountRequest request, Action<OAuthAuthorizationStarted>? authorizationStarted = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> SetEnabledAsync(AccountId account, bool enabled, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AccountRemovalResult> RemoveAccountAsync(AccountId account) => throw new NotSupportedException();

        public Task<ReauthorizationResult> ReauthorizeWithPasswordAsync(AccountId account, string password, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ReauthorizationResult> ReauthorizeWithOAuthAsync(AccountId account, Action<OAuthAuthorizationStarted>? authorizationStarted = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CertificateTrustResult> TrustCertificateAsync(AccountId account, MailService service, string sha256, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class StubConnectionSettings : IAccountSettingsStore
    {
        public Task<AccountSettingsReadResult> ReadAsync(AccountId account, CancellationToken cancellationToken = default) =>
            Task.FromResult(AccountSettingsReadResult.Unavailable(AccountSettingsStatus.NotConfigured));

        public Task<bool> WriteAsync(AccountId account, AccountConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlySet<SecretId>> ListSecretsAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class StubNavigation : IAccountSettingsNavigation
    {
        public void AddAccount()
        {
        }

        public Task ReconfigureAsync(AccountId account) => Task.CompletedTask;

        public void OpenIdentities(AccountId account)
        {
        }

        public void AssignFolderRole(AccountId account, FolderId folder)
        {
        }

        public void OpenSmartTriageSettings()
        {
        }
    }

    private sealed class StubRemoval : IAccountRemoval
    {
        public Task<AccountRemovalImpact?> GetImpactAsync(AccountId account, CancellationToken cancellationToken) => Task.FromResult<AccountRemovalImpact?>(null);

        public Task<AccountRemovalResult> RemoveAsync(AccountId account) => throw new NotSupportedException();
    }

    private sealed class MemorySettingsStore : MailDesk.Core.Settings.ISettingsStore
    {
        private readonly Dictionary<string, object?> _sections = [];

        public MailDesk.Core.Settings.SettingsRecovery? Recovery => null;

        public T Read<T>(string section, T defaultValue) => _sections.TryGetValue(section, out object? value) && value is T typed ? typed : defaultValue;

        public void Write<T>(string section, T value) => _sections[section] = value;
    }
}
