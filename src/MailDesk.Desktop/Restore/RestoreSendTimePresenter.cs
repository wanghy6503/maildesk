using System.Windows;
using MailDesk.Desktop.Sending;
using MailDesk.Presentation.Outbox;
using MailDesk.Presentation.Sending;

namespace MailDesk.Desktop.Restore;

/// <summary>
/// 還原核對頁的「選擇寄送時間」：以延後寄送的選擇器視窗（強制回應）讓使用者選擇時間。擁有者是目前作用中的視窗
/// （按下按鈕的設定中心），沒有作用中的視窗時是主視窗。視窗關閉之後才返回，這時選擇器的結果已經完成。
/// </summary>
internal sealed class RestoreSendTimePresenter : IOutboxSendTimePresenter
{
    public void Show(SendLaterPickerViewModel picker)
    {
        ArgumentNullException.ThrowIfNull(picker);
        Window? owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current?.MainWindow;
        var window = new SendLaterWindow(picker);
        if (owner is { IsLoaded: true })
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
