using System.Windows;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Workspace;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.WebView.Tests.Accessibility;

/// <summary>
/// 主視窗外殼（範例資料）、獨立閱讀視窗與撰寫視窗：以桌面程式的組合根建立並接上外殼，在行程內走訪自動化樹並要求沒有任何違規。
/// 視窗在畫面之外、以作業系統層級停用，不取得前景、不送出任何輸入。
/// </summary>
public sealed class MainWindowAuditTests
{
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task The_main_window_names_every_region_and_control_with_one_and_with_several_conversations_selected()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: true, shellPresenters: true);
            Window window = await host.ShowMainWindowAsync(theme);
            var list = host.Provider.GetRequiredService<ThreadListViewModel>();
            var workspace = host.Provider.GetRequiredService<WorkspaceContext>();
            await WaitUntilAsync(() => list.Rows.Count > 2, "the sample conversations did not load");

            workspace.Click(list.Rows[0].Id);
            await AuditHost.SettleAsync();
            List<AutomationFinding> findings = [.. AutomationAudit.Inspect("main:one", window)];
            Assert.True(AutomationAudit.InteractiveCount(window) >= 30, "The main window shows almost no controls.");

            workspace.Toggle(list.Rows[1].Id);
            workspace.Toggle(list.Rows[2].Id);
            await WaitUntilAsync(
                () => AuditHost.Descendants(window).OfType<FrameworkElement>()
                    .Any(element => System.Windows.Automation.AutomationProperties.GetAutomationId(element) == "MailDesk.ReadingPane.Batch" && element.IsVisible),
                "the batch panel did not appear");
            await AuditHost.SettleAsync();
            findings.AddRange(AutomationAudit.Inspect("main:batch", window));

            AssertNoFindings(findings);
        });
    }

    [Fact]
    public async Task The_quick_settings_and_the_shortcut_help_name_every_control()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: true, shellPresenters: true);
            Window main = await host.ShowMainWindowAsync(theme);
            object shell = main.DataContext;

            // 兩者在主視窗中是彈出層：彈出層會被限制在螢幕範圍內，所以另外放進畫面之外的視窗
            var settings = AuditHost.Create<FrameworkElement>("MailDesk.Desktop.Views.SettingsFlyoutView");
            settings.DataContext = shell;
            Window settingsWindow = await host.HostAsync(settings, "MailDesk.Audit.QuickSettings");

            var help = AuditHost.Create<FrameworkElement>("MailDesk.Desktop.ShortcutHelp.ShortcutHelpView");
            object helpModel = shell.GetType().GetProperty("ShortcutHelp")!.GetValue(shell)!;
            ((MailDesk.Presentation.Commands.OverlayViewModel)helpModel).Open();
            help.DataContext = helpModel;
            Window helpWindow = await host.HostAsync(help, "MailDesk.Audit.ShortcutHelp");

            AssertNoFindings(
            [
                .. AutomationAudit.Inspect("quickSettings", settingsWindow),
                .. AutomationAudit.Inspect("shortcutHelp", helpWindow),
            ]);
            Assert.True(AutomationAudit.InteractiveCount(settingsWindow) >= 4);
            Assert.True(AutomationAudit.InteractiveCount(helpWindow) >= 2);
        });
    }

    [Fact]
    public async Task The_standalone_reader_window_names_every_control()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: true, shellPresenters: true);
            await host.ShowMainWindowAsync(theme);
            var list = host.Provider.GetRequiredService<ThreadListViewModel>();
            await WaitUntilAsync(() => list.Rows.Count > 0, "the sample conversations did not load");

            var reader = (Window)host.Provider.GetRequiredService<IStandaloneReaderPlatform>().Create(list.Rows[0].Id, fullContent: null);
            await host.ShowAsync(reader);
            await AuditHost.SettleAsync();

            AssertNoFindings(AutomationAudit.Inspect("reader", reader));
            Assert.True(AutomationAudit.InteractiveCount(reader) >= 8, "The reader window shows almost no controls.");
        });
    }

    [Fact]
    public async Task The_compose_window_names_every_field_and_command()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false, shellPresenters: true);
            await host.AddAccountAsync("me@example.com", "Me");

            // 撰寫的按鍵與命令在外殼接上時才啟動
            await host.ShowMainWindowAsync(theme);
            object shell = host.Service("MailDesk.Desktop.Compose.ComposeShell");
            var launcher = (ComposeLauncher)shell.GetType().GetProperty("Launcher")!.GetValue(shell)!;
            var services = AuditHost.Field<ComposeServices>(launcher, "_services");
            DraftCreateResult created = await services.Drafts.CreateAsync(
                new DraftCreateRequest(DraftKind.New, DraftFormat.Html),
                TestContext.Current.CancellationToken);
            using var compose = new ComposeViewModel(created.Draft!.Value, services);
            Assert.True(await compose.LoadAsync(TestContext.Current.CancellationToken));

            var window = AuditHost.Create<Window>("MailDesk.Desktop.Compose.ComposeWindow");
            theme.Attach(window);
            AuditHost.Call(window, "Attach", compose, shell);
            await host.ShowAsync(window);
            compose.Recipients.To.InputText = "friend@example.org";
            compose.Recipients.To.CommitInput();
            await AuditHost.SettleAsync();

            AssertNoFindings(AutomationAudit.Inspect("compose", window));
            Assert.True(AutomationAudit.InteractiveCount(window) >= 8, "The compose window shows almost no controls.");
            AuditHost.Call(window, "CloseFromHost");
        });
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string failure)
    {
        DateTime deadline = DateTime.UtcNow + LoadTimeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, failure);
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    private static void AssertNoFindings(IReadOnlyList<AutomationFinding> findings) =>
        Assert.True(
            findings.Count == 0,
            $"The automation tree has {findings.Count} accessibility problem(s):{Environment.NewLine}"
                + string.Join(Environment.NewLine, findings.Select(finding => "  " + finding)));
}
