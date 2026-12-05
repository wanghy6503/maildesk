using System.Windows;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Sending;

namespace MailDesk.Desktop.Sending;

/// <summary>
/// 以強制回應視窗顯示延後寄送的選擇器。擁有者是目前作用中的視窗（按下延後寄送的撰寫檢視所在的主視窗或獨立撰寫視窗），
/// 沒有作用中的視窗時是主視窗。視窗關閉之後才返回，這時選擇器的結果已經完成。
/// </summary>
internal sealed class SendLaterPresenter : ISendLaterPresenter
{
    public void Show(ComposeViewModel compose, SendLaterPickerViewModel picker)
    {
        ArgumentNullException.ThrowIfNull(compose);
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
