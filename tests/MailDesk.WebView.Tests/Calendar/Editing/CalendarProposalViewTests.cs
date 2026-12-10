using System.Windows;
using System.Windows.Controls;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.WebView.Tests.Accessibility;
using MailDesk.WebView.Tests.WebRegion;

namespace MailDesk.WebView.Tests.Calendar.Editing;

/// <summary>
/// 提議新時間的對話框在行程內承載（畫面之外、不啟用）：計時的事件與全天的事件、顯示時間錯誤時的自動化樹稽核，
/// 每個欄位與按鈕都有名稱；全天的事件沒有時刻的欄位。不擷取螢幕、不送出作業系統層級的輸入。
/// </summary>
public sealed class CalendarProposalViewTests
{
    [Fact]
    public async Task The_proposal_dialog_names_every_field_and_button_and_its_time_error()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using AuditHost host = AuditHost.ForWindowsOnly();
            var timed = new CalendarProposalViewModel(
                new CalendarProposalRequest("週會", CalendarTime.At(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero)), CalendarTime.At(new DateTimeOffset(2026, 12, 10, 2, 0, 0, TimeSpan.Zero))),
                TimeZoneInfo.Utc);
            timed.StartTime = "x";
            timed.SendCommand.Execute(null);
            Window timedWindow = await HostAsync(host, timed, "MailDesk.Audit.CalendarProposal.Timed");

            var allDay = new CalendarProposalViewModel(
                new CalendarProposalRequest("旅行", CalendarTime.OnDate(new DateOnly(2026, 12, 24)), CalendarTime.OnDate(new DateOnly(2026, 12, 26))),
                TimeZoneInfo.Utc);
            Window allDayWindow = await HostAsync(host, allDay, "MailDesk.Audit.CalendarProposal.AllDay");

            IReadOnlyList<AutomationFinding> findings =
            [
                .. AutomationAudit.Inspect("calendar:proposal:timed", timedWindow),
                .. AutomationAudit.Inspect("calendar:proposal:allDay", allDayWindow),
            ];
            Assert.True(
                findings.Count == 0,
                $"The automation tree has {findings.Count} accessibility problem(s):{Environment.NewLine}"
                    + string.Join(Environment.NewLine, findings.Select(finding => "  " + finding)));
            Assert.True(AutomationAudit.InteractiveCount(timedWindow) >= 7);
            Assert.True(Find(timedWindow, "MailDesk.Calendar.Proposal.Error").IsVisible);
            Assert.True(Find(timedWindow, "MailDesk.Calendar.Proposal.StartTime").IsVisible);
            Assert.False(Find(allDayWindow, "MailDesk.Calendar.Proposal.StartTime").IsVisible);
        });
    }

    private static async Task<Window> HostAsync(AuditHost host, CalendarProposalViewModel proposal, string automationId)
    {
        var view = AuditHost.Create<FrameworkElement>("MailDesk.Desktop.Calendar.Editing.CalendarProposalView");
        view.DataContext = proposal;
        Window window = await host.HostAsync(new Grid { Children = { view } }, automationId);
        await AuditHost.SettleAsync();
        return window;
    }

    private static FrameworkElement Find(Window window, string automationId) =>
        AuditHost.Descendants(window).OfType<FrameworkElement>().First(element => System.Windows.Automation.AutomationProperties.GetAutomationId(element) == automationId);
}
