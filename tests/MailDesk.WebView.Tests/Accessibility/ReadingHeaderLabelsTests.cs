using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Workspace;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.WebView.Tests.Accessibility;

/// <summary>
/// 閱讀窗格標頭的標籤區：有標籤時顯示每個標籤，整組以「標籤：…」為名、每個標籤念出自己的名稱，自動化樹沒有違規；
/// 沒有標籤時不出現。範例資料沒有使用標籤的帳號，所以標籤以閱讀區的屬性直接設定。
/// 主視窗建立在畫面之外、以作業系統層級停用，不取得前景、不送出任何輸入。
/// </summary>
public sealed class ReadingHeaderLabelsTests
{
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task The_header_labels_are_shown_with_a_group_name_and_each_label_is_named()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: true, shellPresenters: true);
            Window window = await host.ShowMainWindowAsync(theme);
            var list = host.Provider.GetRequiredService<ThreadListViewModel>();
            var workspace = host.Provider.GetRequiredService<WorkspaceContext>();
            var reading = host.Provider.GetRequiredService<ReadingViewModel>();
            await WaitUntilAsync(() => list.Rows.Count > 0, "the sample conversations did not load");
            workspace.Click(list.Rows[0].Id);
            await WaitUntilAsync(() => reading.State == ReadingState.Thread && reading.Subject is not null, "the conversation did not open");
            await AuditHost.SettleAsync();

            FrameworkElement labels = AuditHost.Descendants(window).OfType<FrameworkElement>()
                .Single(element => AutomationProperties.GetAutomationId(element) == "MailDesk.ReadingPane.Labels");
            Assert.False(labels.IsVisible);

            typeof(ReadingViewModel).GetProperty(nameof(ReadingViewModel.HeaderLabels))!.SetValue(reading, new[] { "Work", "Travel" });
            await AuditHost.SettleAsync();

            Assert.True(labels.IsVisible);
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(labels);
            Assert.NotNull(peer);
            Assert.Equal(reading.HeaderLabelsName, peer.GetName());
            Assert.Contains("Work", reading.HeaderLabelsName, StringComparison.Ordinal);
            List<string> names = [.. Named(peer)];
            Assert.Contains("Work", names);
            Assert.Contains("Travel", names);

            IReadOnlyList<AutomationFinding> findings = [.. AutomationAudit.Inspect("main:labels", window)];
            Assert.True(
                findings.Count == 0,
                $"The automation tree has {findings.Count} accessibility problem(s):{Environment.NewLine}"
                    + string.Join(Environment.NewLine, findings.Select(finding => "  " + finding)));
        });
    }

    /// <summary>對等項之下所有有名稱的後代的名稱。</summary>
    private static IEnumerable<string> Named(AutomationPeer peer)
    {
        foreach (AutomationPeer child in peer.GetChildren() ?? [])
        {
            if (child.GetName() is { Length: > 0 } name)
            {
                yield return name;
            }

            foreach (string nested in Named(child))
            {
                yield return nested;
            }
        }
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
