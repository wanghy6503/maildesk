using System.Windows;
using System.Windows.Automation;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.WebView.Tests.Accessibility;
using MailDesk.WebView.Tests.Calendar.Editing;
using MailDesk.WebView.Tests.WebRegion;

namespace MailDesk.WebView.Tests.Calendar;

/// <summary>
/// 行事曆右側的事件編輯器在行程內承載（畫面之外、不啟用）：開啟時取代詳情、寬度在編輯器的範圍內、自動化樹沒有問題，Esc 關閉它。
/// 不擷取螢幕、不送出作業系統層級的輸入。
/// </summary>
public sealed class CalendarEditorPaneViewTests
{
    [Fact]
    public async Task The_editor_takes_the_place_of_the_details_and_escape_closes_it()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarScreen screen = await CalendarScreen.OpenAsync(
                CalendarScreen.SampleWeek(),
                editor: CalendarEditorScreen.CreateFactory(new CalendarEditorScreen.Editing()));
            screen.Calendar.Activate(screen.Calendar.Items.First(item => item.Title == "Customer call"));
            await screen.SettleAsync();
            Assert.True(Find(screen, "MailDesk.Calendar.Details").IsVisible);

            Assert.True(await screen.Calendar.NewEventAsync());
            await screen.SettleAsync();

            FrameworkElement editor = Find(screen, "MailDesk.Calendar.Editor");
            Assert.True(editor.IsVisible);
            Assert.False(Find(screen, "MailDesk.Calendar.Details").IsVisible);
            Assert.InRange(editor.ActualWidth, 320, 400);
            IReadOnlyList<AutomationFinding> findings = AutomationAudit.Inspect("calendar:editor", screen.Window);
            Assert.True(
                findings.Count == 0,
                $"The automation tree has {findings.Count} accessibility problem(s):{Environment.NewLine}"
                    + string.Join(Environment.NewLine, findings.Select(finding => "  " + finding)));

            CalendarEventEditorViewModel model = screen.Calendar.Editor!;
            Assert.True(screen.Calendar.HandleEscape());
            await model.CurrentClose;
            await screen.SettleAsync();

            Assert.False(editor.IsVisible);
            Assert.False(screen.Calendar.IsSidePaneOpen);
        });
    }

    private static FrameworkElement Find(CalendarScreen screen, string automationId) =>
        AuditHost.Descendants(screen.View).OfType<FrameworkElement>().First(element => AutomationProperties.GetAutomationId(element) == automationId);
}
