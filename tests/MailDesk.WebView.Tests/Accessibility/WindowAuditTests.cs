using System.Windows;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Updates;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Backup;
using MailDesk.Presentation.Compose.Management;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.LocalArchive;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Settings.Center;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.WebView.Tests.Accessibility;

/// <summary>
/// 設定中心之外的視窗與覆蓋介面：以桌面程式的組合根建立，在行程內走訪自動化樹並要求沒有任何違規。
/// 每個畫面都先放入至少一筆資料，清單項目的範本才會真的建立；也要求畫面上確實有可以操作的控制項，
/// 避免什麼都沒有建立出來卻以零違規通過。視窗在畫面之外、不啟用，不取得前景、不送出任何輸入。
/// </summary>
public sealed class WindowAuditTests
{
    private const string Address = "me@example.com";

    [Fact]
    public async Task The_settings_center_window_names_its_search_categories_and_pages()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false);
            IReadOnlyList<AuditHost.PageRegistration> pages = host.SettingsPages();
            var center = new SettingsCenterViewModel(pages.Select(page =>
                new SettingsCenterPageSource(page.Descriptor, context => page.Create(host.Provider, context))));
            Window window = AuditHost.Create<Window>(
                "MailDesk.Desktop.SettingsCenter.SettingsCenterWindow",
                center,
                (IReadOnlyDictionary<string, Type>)pages.ToDictionary(page => page.Descriptor.Id, page => page.View),
                (Action<Task>)(_ => { }));
            await host.ShowAsync(window);
            Assert.True(await center.ShowAsync(pages[0].Descriptor.Id));
            await AuditHost.SettleAsync();

            AssertAudited("settingsCenter", window, minimumControls: 15);
        });
    }

    [Fact]
    public async Task The_rules_window_names_its_account_list_rules_and_editor()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false);
            await host.AddAccountAsync(Address, "Me");
            object shell = host.Provider.GetRequiredService<IRulesLauncher>();
            using var rules = new RulesViewModel(AuditHost.Field<RulesServices>(shell, "_services"));
            Window window = AuditHost.Create<Window>("MailDesk.Desktop.Rules.RulesWindow", rules, (Action<Task>)(_ => { }));
            await host.ShowAsync(window);
            await rules.LoadAsync(null, null);
            await rules.NewAsync();
            await AuditHost.SettleAsync();
            Assert.NotEmpty(rules.Accounts);

            AssertAudited("rules", window, minimumControls: 10);
        });
    }

    [Fact]
    public async Task The_identities_window_names_every_page_list_and_field()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false);
            AccountId account = await host.AddAccountAsync(Address, "Me");
            object shell = host.Provider.GetRequiredService<IComposeManagementLauncher>();
            var management = new ComposeManagementViewModel(AuditHost.Field<ComposeManagementServices>(shell, "_services"));
            Window window = AuditHost.Create<Window>(
                "MailDesk.Desktop.Compose.Management.ComposeManagementWindow",
                management,
                AuditHost.Field<object>(shell, "_editorHost"),
                (Action<Task>)(_ => { }));
            await host.ShowAsync(window);
            await management.LoadAsync(account);
            List<AutomationFinding> findings = [];
            foreach (ComposeManagementPage page in Enum.GetValues<ComposeManagementPage>())
            {
                management.Page = page;
                await AuditHost.SettleAsync();
                findings.AddRange(AutomationAudit.Inspect($"identities:{page}", window));
                Assert.True(AutomationAudit.InteractiveCount(window) >= 5, $"The {page} page shows almost no controls.");
            }

            AssertNoFindings(findings);
        });
    }

    [Fact]
    public async Task The_ai_management_window_names_every_page()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false);
            object shell = host.Provider.GetRequiredService<IAiSettingsLauncher>();
            var services = AuditHost.Field<IServiceProvider>(shell, "_services");
            var registrations = AuditHost.Field<System.Collections.IEnumerable>(shell, "_pages").Cast<object>().ToList();
            using var settings = new AiSettingsViewModel(registrations.Select(registration =>
            {
                var create = (Func<IServiceProvider, AiSettingsPageContext, IAiSettingsPage>)registration.GetType().GetProperty("Create")!.GetValue(registration)!;
                return (AiSettingsPageFactory)(context => create(services, context));
            }));
            IEnumerable<(Type Page, Type View)> views = registrations.Select(registration => (
                (Type)registration.GetType().GetProperty("Page")!.GetValue(registration)!,
                (Type)registration.GetType().GetProperty("View")!.GetValue(registration)!));
            Window window = AuditHost.Create<Window>("MailDesk.Desktop.Ai.AiSettingsWindow", settings, views, (Action<Task>)(_ => { }));
            await host.ShowAsync(window);
            await settings.LoadAsync();
            Assert.NotEmpty(settings.Pages);

            List<AutomationFinding> findings = [];
            foreach (IAiSettingsPage page in settings.Pages)
            {
                settings.ShowPage(page.Id);
                await AuditHost.SettleAsync();
                findings.AddRange(AutomationAudit.Inspect($"ai:{page.Id}", window));
            }

            AssertNoFindings(findings);
            Assert.True(AutomationAudit.InteractiveCount(window) >= 5);
        });
    }

    [Fact]
    public async Task The_attention_center_names_each_item_and_its_actions()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false);
            var attention = new AttentionService(time: TimeProvider.System);
            attention.Set("audit", new AttentionItem(
                "audit.problem",
                "1",
                "Inbox is full",
                "The server refused new mail.",
                DateTimeOffset.UtcNow,
                AttentionSeverity.Error,
                AttentionPriority.AccountCannotSync,
                AttentionAction.Of("Fix", () => { }))
            { DismissState = "1" });
            using var center = new AttentionCenterViewModel(attention, TimeProvider.System);
            center.IsOpen = true;
            var view = AuditHost.Create<FrameworkElement>("MailDesk.Desktop.Attention.AttentionCenterView");
            view.DataContext = center;
            Window window = await host.HostAsync(view, "MailDesk.Audit.Attention");
            Assert.NotEmpty(center.Rows);

            AssertAudited("attention", window, minimumControls: 2);
        });
    }

    [Fact]
    public async Task Every_account_wizard_step_reachable_offline_names_its_fields()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false);
            var wizard = host.Provider.GetRequiredService<AccountWizardViewModel>();
            wizard.Open();
            var view = AuditHost.Create<FrameworkElement>("MailDesk.Desktop.Accounts.AccountWizardView");
            view.DataContext = wizard;
            Window window = await host.HostAsync(view, "MailDesk.Audit.AccountWizard");
            Assert.Equal(AccountWizardStep.Address, wizard.Step);
            List<AutomationFinding> findings = [.. AutomationAudit.Inspect("accountWizard:Address", window)];

            // 不是內建供應者的網域：直接到手動設定，不連線
            wizard.EmailAddress = Address;
            await wizard.NextCommand.ExecuteAsync(null);
            await AuditHost.SettleAsync();
            Assert.Equal(AccountWizardStep.ManualSettings, wizard.Step);
            findings.AddRange(AutomationAudit.Inspect("accountWizard:ManualSettings", window));
            Assert.True(AutomationAudit.InteractiveCount(window) >= 8);

            AssertNoFindings(findings);
            wizard.Close();
        });
    }

    [Fact]
    public async Task The_upload_destination_dialog_names_each_folder()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false);
            var picker = new UploadDestinationPickerViewModel(
            [
                new UploadDestination(new AccountId(1), "Work", new FolderId(1), "Inbox"),
                new UploadDestination(new AccountId(1), "Work", new FolderId(2), "Projects"),
                new UploadDestination(new AccountId(2), "Home", new FolderId(3), "Inbox"),
            ]);
            Window window = AuditHost.Create<Window>("MailDesk.Desktop.LocalArchive.UploadDestinationWindow", picker, theme);
            await host.ShowAsync(window);

            AssertAudited("uploadDestination", window, minimumControls: 4);
        });
    }

    /// <summary>
    /// 備份與還原自己的對話框：還原前的確認（在設定中心視窗中以對話框呈現）與還原核對頁選擇寄送時間的視窗。
    /// 選擇備份檔與資料夾的是系統的檔案對話框，不在本稽核的範圍內。
    /// </summary>
    [Fact]
    public async Task The_backup_and_restore_dialogs_name_their_message_and_choices()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false);
            IReadOnlyList<AuditHost.PageRegistration> pages = host.SettingsPages();
            var center = new SettingsCenterViewModel(pages.Select(page =>
                new SettingsCenterPageSource(page.Descriptor, context => page.Create(host.Provider, context))));
            Window window = AuditHost.Create<Window>(
                "MailDesk.Desktop.SettingsCenter.SettingsCenterWindow",
                center,
                (IReadOnlyDictionary<string, Type>)pages.ToDictionary(page => page.Descriptor.Id, page => page.View),
                (Action<Task>)(_ => { }));
            await host.ShowAsync(window);
            Assert.NotNull(center.Confirmations);
            _ = center.Confirmations.ConfirmAsync(new ConfirmationRequest(
                BackupStrings.Get("Restore.Confirm.Title"),
                BackupStrings.Get("Restore.Confirm.Message"),
                BackupStrings.Get("Restore.Confirm.Primary"))
            {
                IsDestructive = true,
            });
            await AuditHost.SettleAsync();
            List<AutomationFinding> findings = [.. AutomationAudit.Inspect("restore:confirm", window)];

            var picker = new MailDesk.Presentation.Sending.SendLaterPickerViewModel(TimeProvider.System);
            Window sendTime = AuditHost.Create<Window>("MailDesk.Desktop.Sending.SendLaterWindow", picker);
            await host.ShowAsync(sendTime);
            findings.AddRange(AutomationAudit.Inspect("restore:sendTime", sendTime));

            AssertNoFindings(findings);
            Assert.True(AutomationAudit.InteractiveCount(sendTime) >= 3);
        });
    }

    [Fact]
    public async Task The_snooze_and_reminder_pickers_name_each_choice()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false);
            var presenter = host.Provider.GetRequiredService<MailDesk.Presentation.Commands.IOverlayPresenter>();
            var snooze = new MailDesk.Presentation.Snooze.SnoozePickerViewModel(presenter, TimeProvider.System, (_, _) => { });
            snooze.Open([new ThreadId(1)]);
            var snoozeView = AuditHost.Create<FrameworkElement>("MailDesk.Desktop.Snooze.SnoozePickerView");
            snoozeView.DataContext = snooze;
            Window snoozeWindow = await host.HostAsync(snoozeView, "MailDesk.Audit.Snooze");

            var reminder = new MailDesk.Presentation.Reminders.ReminderPickerViewModel(presenter, TimeProvider.System);
            reminder.Open(_ => { });
            var reminderView = AuditHost.Create<FrameworkElement>("MailDesk.Desktop.Reminders.ReminderPickerView");
            reminderView.DataContext = reminder;
            Window reminderWindow = await host.HostAsync(reminderView, "MailDesk.Audit.Reminder");

            AssertNoFindings(
            [
                .. AutomationAudit.Inspect("snoozePicker", snoozeWindow),
                .. AutomationAudit.Inspect("reminderPicker", reminderWindow),
            ]);
            Assert.True(AutomationAudit.InteractiveCount(snoozeWindow) >= 4);
            Assert.True(AutomationAudit.InteractiveCount(reminderWindow) >= 4);
        });
    }

    [Theory]
    [InlineData(UpdateState.UpdateAvailable)]
    [InlineData(UpdateState.Downloading)]
    [InlineData(UpdateState.ReadyToApply)]
    [InlineData(UpdateState.Failed)]
    public async Task The_about_page_names_its_update_controls_when_updates_are_available(UpdateState state)
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            var updates = new FixedUpdates(new UpdateStatus(state, "9.9.9", 40, DateTimeOffset.UtcNow));
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false, updates: updates);
            AuditHost.PageRegistration about = host.SettingsPages().Single(page => page.Descriptor.Id == "about");
            FrameworkElement view = await host.SettingsPageViewAsync(about, TimeSpan.FromSeconds(15));
            Window window = await host.HostAsync(view, "MailDesk.Audit.About");

            AssertAudited($"about:{state}", window, minimumControls: 6);
        });
    }

    private static void AssertAudited(string screen, Window window, int minimumControls)
    {
        AssertNoFindings(AutomationAudit.Inspect(screen, window));
        int controls = AutomationAudit.InteractiveCount(window);
        Assert.True(controls >= minimumControls, $"{screen} shows only {controls} interactive control(s); the audit may not have seen the real content.");
    }

    private static void AssertNoFindings(IReadOnlyList<AutomationFinding> findings) =>
        Assert.True(
            findings.Count == 0,
            $"The automation tree has {findings.Count} accessibility problem(s):{Environment.NewLine}"
                + string.Join(Environment.NewLine, findings.Select(finding => "  " + finding)));

    /// <summary>有更新來源、狀態固定的更新服務；不連線、不下載。</summary>
    private sealed class FixedUpdates(UpdateStatus status) : IUpdateService
    {
        public event EventHandler? StatusChanged
        {
            add { }
            remove { }
        }

        public bool IsAvailable => true;

        public string CurrentVersion => "1.0.0";

        public UpdateStatus Status => status;

        public Task CheckAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DownloadAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public bool ApplyAndRestart() => false;
    }
}
