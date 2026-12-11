using System.Windows;
using System.Windows.Automation;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Reading.Safety;
using MailDesk.Presentation.Status;
using MailDesk.WebView.Tests.Accessibility;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>
/// 獨立閱讀視窗與閱讀窗格是同一個閱讀元件：以桌面程式的組合根（郵件資料庫，不是範例資料）建立視窗時，它的閱讀區也有邀請卡片的
/// 行事曆動作、提議新時間的對話框與郵件卡片的「退訂」；退訂的確認與連結確認都在這個視窗上，不是主視窗。
/// 視窗不顯示、不取得前景，只檢查組合出的閱讀區。
/// </summary>
public sealed class StandaloneReaderActionsTests
{
    [Fact]
    public async Task The_standalone_reader_has_the_calendar_actions_and_unsubscribe_and_confirms_them_in_its_own_window()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false, shellPresenters: true);
            await host.ShowMainWindowAsync(theme);
            ReadingViewModel main = host.Provider.GetRequiredService<ReadingViewModel>();

            var window = (Window)host.Provider.GetRequiredService<IStandaloneReaderPlatform>().Create(new ThreadId(1), fullContent: null);
            try
            {
                ReadingViewModel reading = AuditHost.Field<ReadingViewModel>(window, "_reading");

                IInviteCalendarActions actions = AuditHost.Field<IInviteCalendarActions>(main, "_inviteActions");
                Assert.NotNull(actions);
                Assert.Same(actions, AuditHost.Field<IInviteCalendarActions>(reading, "_inviteActions"));
                ICalendarProposalDialog dialog = AuditHost.Field<ICalendarProposalDialog>(main, "_proposalDialog");
                Assert.NotNull(dialog);
                Assert.Same(dialog, AuditHost.Field<ICalendarProposalDialog>(reading, "_proposalDialog"));

                // 退訂另建一份：它的確認與連結確認是這個視窗的，不是主視窗的
                UnsubscribeActions unsubscribe = AuditHost.Field<UnsubscribeActions>(reading, "_unsubscribe");
                Assert.NotNull(unsubscribe);
                Assert.NotSame(AuditHost.Field<UnsubscribeActions>(main, "_unsubscribe"), unsubscribe);
                ConfirmationService confirmations = AuditHost.Field<ConfirmationService>(reading, "_confirmations");
                Assert.Same(window, AuditHost.Field<IConfirmationPresenter>(confirmations, "_presenter"));
                Assert.Same(confirmations, AuditHost.Field<ConfirmationService>(unsubscribe, "_confirmations"));
                Assert.Same(confirmations, AuditHost.Field<ConfirmationService>(AuditHost.Field<LinkConfirmation>(unsubscribe, "_links"), "_confirmations"));
                Assert.NotSame(AuditHost.Field<ConfirmationService>(main, "_confirmations"), confirmations);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task The_standalone_reader_follows_the_auto_mark_read_delay_and_the_account_status_of_the_main_window()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false, shellPresenters: true);
            await host.ShowMainWindowAsync(theme);
            ReadingViewModel main = host.Provider.GetRequiredService<ReadingViewModel>();
            SyncStatusViewModel status = host.Provider.GetRequiredService<SyncStatusViewModel>();
            object shell = host.Service("MailDesk.Desktop.Operations.MailOperationsShell");
            var owner = (AutoMarkRead?)shell.GetType().GetProperty("AutoMarkRead")!.GetValue(shell);
            Assert.NotNull(owner);

            var window = (Window)host.Provider.GetRequiredService<IStandaloneReaderPlatform>().Create(new ThreadId(1), fullContent: null);
            try
            {
                // 內文因帳號問題無法下載時，兩個閱讀區都以同一個帳號狀態說明並提供動作
                ReadingViewModel reading = AuditHost.Field<ReadingViewModel>(window, "_reading");
                Assert.Same(status, AuditHost.Field<SyncStatusViewModel>(main, "_accountStatus"));
                Assert.Same(status, AuditHost.Field<SyncStatusViewModel>(reading, "_accountStatus"));

                // 設定改變主視窗的延遲時，開著的視窗立即跟著改
                AutoMarkRead follower = Assert.IsType<AutoMarkRead>(AuditHost.Field<IDisposable>(window, "_autoMarkRead"));
                Assert.Same(owner, AuditHost.Field<AutoMarkRead>(follower, "_owner"));
                AutoMarkReadDelay changed = owner.Setting == AutoMarkReadDelay.TwoSeconds ? AutoMarkReadDelay.Immediate : AutoMarkReadDelay.TwoSeconds;
                owner.Setting = changed;
                Assert.Equal(changed, follower.Setting);
            }
            finally
            {
                window.Close();
            }
        });
    }
    [Fact]
    public async Task The_standalone_reader_shows_the_thread_labels_under_the_subject_like_the_reading_pane()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false, shellPresenters: true);
            await host.ShowMainWindowAsync(theme);

            var window = (Window)host.Provider.GetRequiredService<IStandaloneReaderPlatform>().Create(new ThreadId(1), fullContent: null);
            try
            {
                ReadingViewModel reading = AuditHost.Field<ReadingViewModel>(window, "_reading");
                // 視窗不顯示，視覺樹沒有建立：以標頭中具名的元素檢查
                var labels = AuditHost.Field<System.Windows.Controls.ItemsControl>(window, "Labels");
                Assert.Equal("MailDesk.ReaderWindow.Labels", AutomationProperties.GetAutomationId(labels));
                Assert.Equal(Visibility.Collapsed, labels.Visibility);

                typeof(ReadingViewModel).GetProperty(nameof(ReadingViewModel.HeaderLabels))!.SetValue(reading, new[] { "Work", "Travel" });
                await AuditHost.SettleAsync();

                Assert.Equal(Visibility.Visible, labels.Visibility);
                Assert.Equal(reading.HeaderLabelsName, AutomationProperties.GetName(labels));
                Assert.Equal(["Work", "Travel"], labels.ItemsSource.Cast<string>());

                typeof(ReadingViewModel).GetProperty(nameof(ReadingViewModel.HeaderLabels))!.SetValue(reading, Array.Empty<string>());
                await AuditHost.SettleAsync();
                Assert.Equal(Visibility.Collapsed, labels.Visibility);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
