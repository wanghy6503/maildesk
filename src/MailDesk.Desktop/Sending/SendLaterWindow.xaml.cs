using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Presentation.Sending;

namespace MailDesk.Desktop.Sending;

/// <summary>
/// 延後寄送的選擇器：撰寫檢視所在的視窗擁有的強制回應視窗。選了預設選項或確認了合法的自訂時間就關閉；
/// Esc、取消或關閉視窗都是取消。開啟時焦點在第一個預設選項。
/// </summary>
internal sealed partial class SendLaterWindow
{
    private readonly SendLaterPickerViewModel _picker;

    public SendLaterWindow(SendLaterPickerViewModel picker)
    {
        ArgumentNullException.ThrowIfNull(picker);
        _picker = picker;
        InitializeComponent();
        DataContext = picker;
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Options.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)));
        PreviewKeyDown += OnPreviewKeyDown;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);

        // 沒有選擇就關閉視窗（標題列的關閉、Alt+F4）也是取消；已經有結果時沒有效果
        _picker.Cancel();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnOptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SendLaterOption option })
        {
            _picker.Choose(option);
            Close();
        }
    }

    private void OnScheduleClick(object sender, RoutedEventArgs e) => ConfirmCustom();

    private void OnTimeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ConfirmCustom();
        }
    }

    private void ConfirmCustom()
    {
        if (_picker.ConfirmCustom())
        {
            Close();
            return;
        }

        // 問題就地說明；焦點回到時間，修正後可以直接按 Enter
        CustomTime.Focus();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
