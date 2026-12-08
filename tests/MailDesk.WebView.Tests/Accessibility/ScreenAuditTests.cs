using System.Windows;
using MailDesk.DesignSystem.Theming;
using MailDesk.Presentation.CommandPalette;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.WebView.Tests.Accessibility;

/// <summary>
/// 逐一建立每個主要畫面，在行程內走訪它的自動化樹並要求沒有任何違規。
/// 視窗建立在畫面之外、不啟用，不取得前景、不擷取螢幕、不送出任何輸入。
/// </summary>
public sealed class ScreenAuditTests
{
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task Every_settings_center_page_names_each_control_for_assistive_technology()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false);
            List<AutomationFinding> findings = [];
            foreach (AuditHost.PageRegistration registration in host.SettingsPages())
            {
                FrameworkElement view = await host.SettingsPageViewAsync(registration, LoadTimeout);
                Window window = await host.HostAsync(view, $"MailDesk.Audit.Settings.{registration.Descriptor.Id}");
                findings.AddRange(AutomationAudit.Inspect($"settings:{registration.Descriptor.Id}", window));
            }

            AssertNoFindings(findings);
        });
    }

    [Fact]
    public async Task The_command_palette_names_each_command_for_assistive_technology()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: true);
            var palette = host.Provider.GetRequiredService<CommandPaletteViewModel>();
            palette.Open();
            await AuditHost.SettleAsync();
            Assert.NotEmpty(palette.Items);

            var view = (FrameworkElement)Activator.CreateInstance(
                AuditHost.DesktopType("MailDesk.Desktop.CommandPalette.CommandPaletteView"))!;
            view.DataContext = palette;
            await AuditHost.LayoutAsync(view);
            Window window = await host.HostAsync(view, "MailDesk.Audit.CommandPalette");
            AssertNoFindings(AutomationAudit.Inspect("commandPalette", window));
        });
    }

    /// <summary>
    /// 字級放到最大時，設定中心每一頁的操作都還在：視窗放不下的部分以捲動到達，
    /// 不會有可以操作的控制項被壓到沒有大小。Windows 自己的「文字大小」不影響 WPF，
    /// 應用程式的字級偏好是唯一的放大來源，兩者不相乘。
    /// </summary>
    [Fact]
    public async Task Every_settings_center_page_keeps_its_controls_usable_at_the_largest_text_size()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            AppearanceSettings original = theme.Settings;
            theme.Apply(original with { FontScale = FontScale.Largest });
            try
            {
                await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false);
                List<string> squashed = [];
                foreach (AuditHost.PageRegistration registration in host.SettingsPages())
                {
                    FrameworkElement view = await host.SettingsPageViewAsync(registration, LoadTimeout);
                    Window window = await host.HostAsync(view, $"MailDesk.Audit.Large.{registration.Descriptor.Id}");
                    squashed.AddRange(AutomationAudit.UnusableControls($"settings:{registration.Descriptor.Id}", window));
                }

                Assert.True(
                    squashed.Count == 0,
                    $"At the largest text size {squashed.Count} control(s) lost their size:{Environment.NewLine}"
                        + string.Join(Environment.NewLine, squashed.Select(entry => "  " + entry)));
            }
            finally
            {
                theme.Apply(original);
            }
        });
    }

    private static void AssertNoFindings(IReadOnlyList<AutomationFinding> findings) =>
        Assert.True(
            findings.Count == 0,
            $"The automation tree has {findings.Count} accessibility problem(s):{Environment.NewLine}"
                + string.Join(Environment.NewLine, findings.Select(finding => "  " + finding)));
}
