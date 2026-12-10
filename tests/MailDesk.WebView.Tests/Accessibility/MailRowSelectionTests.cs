using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using MailDesk.DesignSystem.Mail;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Workspace;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.WebView.Tests.Accessibility;

/// <summary>
/// 主視窗清單中的郵件列，以 UI Automation 的選取項目模式操作（輔助技術與語音控制的作法）：
/// 「選取」只選這一列，「加入選取」與「移出選取」才增減。主視窗以範例資料建立在畫面之外、以作業系統層級停用，
/// 不取得前景、不送出任何輸入。
/// </summary>
public sealed class MailRowSelectionTests
{
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task The_selection_item_pattern_selects_one_row_alone_and_adds_or_removes_the_others()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: true, shellPresenters: true);
            Window window = await host.ShowMainWindowAsync(theme);
            var list = host.Provider.GetRequiredService<ThreadListViewModel>();
            var workspace = host.Provider.GetRequiredService<WorkspaceContext>();
            await WaitUntilAsync(() => list.Rows.Count > 2, "the sample conversations did not load");
            ThreadRowViewModel first = list.Rows[0];
            ThreadRowViewModel second = list.Rows[1];
            ThreadRowViewModel third = list.Rows[2];

            workspace.Click(first.Id);
            workspace.Toggle(second.Id);
            workspace.Toggle(third.Id);
            await AuditHost.SettleAsync();
            Assert.Equal(3, workspace.SelectedThreads.Count);

            Selection(window, second).Select();
            await AuditHost.SettleAsync();
            Assert.Equal(new[] { second.Id }, workspace.SelectedThreads);
            Assert.False(workspace.IsReadingViewOverList);

            Selection(window, third).AddToSelection();
            await AuditHost.SettleAsync();
            Assert.Equal(new[] { second.Id, third.Id }.OrderBy(id => id.Value), workspace.SelectedThreads.OrderBy(id => id.Value));

            Selection(window, second).RemoveFromSelection();
            await AuditHost.SettleAsync();
            Assert.Equal(new[] { third.Id }, workspace.SelectedThreads);
        });
    }

    private static ISelectionItemProvider Selection(Window window, ThreadRowViewModel row)
    {
        MailRow control = AuditHost.Descendants(window).OfType<MailRow>().First(candidate => ReferenceEquals(candidate.DataContext, row));
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(control);
        return (ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem);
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
}
