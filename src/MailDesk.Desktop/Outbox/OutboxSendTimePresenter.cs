using System.Windows;
using MailDesk.Desktop.Sending;
using MailDesk.Presentation.Outbox;
using MailDesk.Presentation.Sending;

namespace MailDesk.Desktop.Outbox;

/// <summary>
/// 以延後寄送的選擇器視窗（強制回應）讓使用者選擇新的寄送時間；擁有者是主視窗。視窗關閉之後才返回，
/// 這時選擇器的結果已經完成。
/// </summary>
internal sealed class OutboxSendTimePresenter : IOutboxSendTimePresenter
{
    public void Show(SendLaterPickerViewModel picker)
    {
        ArgumentNullException.ThrowIfNull(picker);
        var window = new SendLaterWindow(picker);
        if (Application.Current?.MainWindow is { IsLoaded: true } owner)
        {
            window.Owner = owner;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        window.ShowDialog();
    }
}
