using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Mailbox;
using MailDesk.DesignSystem.Mail;
using MailDesk.Presentation.Operations;

namespace MailDesk.Desktop.Operations;

/// <summary>把一列的快速動作變成郵件列元件要的動作項目。內容不會變，可用性或狀態改變時由呼叫端重新產生。</summary>
internal static class QuickActionItems
{
    /// <summary>
    /// 一列的按鈕；不可用的按鈕仍然列出並帶著原因，按下時以短暫通知說明原因而不執行。
    /// </summary>
    public static CommandItem[] For(QuickActionsViewModel quickActions, ThreadId thread, Action<string> showUnavailableReason) =>
    [
        .. quickActions.For(thread).Select(item => new CommandItem
        {
            Id = item.CommandId,
            Label = item.Label,
            Icon = item.Icon,
            UnavailableReason = item.UnavailableReason,
            Command = new RelayCommand(() =>
            {
                // 按下時重新判斷：顯示之後可用性可能已經改變
                QuickActionItem current = quickActions.For(thread).First(candidate => candidate.Action == item.Action);
                if (current.UnavailableReason is { } reason)
                {
                    showUnavailableReason(reason);
                    return;
                }

                quickActions.Invoke(thread, item.Action);
            }),
        }),
    ];
}
