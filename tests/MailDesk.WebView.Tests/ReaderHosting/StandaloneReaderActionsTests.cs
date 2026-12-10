using System.Windows;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Reading.Safety;
using MailDesk.Presentation.Windows;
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
}
