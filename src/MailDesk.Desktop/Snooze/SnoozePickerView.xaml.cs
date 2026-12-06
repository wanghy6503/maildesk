using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Presentation.Snooze;

namespace MailDesk.Desktop.Snooze;

/// <summary>
/// 稍後處理的時間選擇器的檢視。資料與行為都在 ViewModel；這裡只把點擊與按鍵轉給它，並處理焦點。
/// 開啟時焦點在第一個時間選項；Esc 由覆蓋介面取消。
/// </summary>
internal sealed partial class SnoozePickerView : UserControl
{
    public SnoozePickerView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                Dispatcher.BeginInvoke(() => Options.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)), DispatcherPriority.Input);
            }
        };
    }

    private SnoozePickerViewModel? Picker => DataContext as SnoozePickerViewModel;

    private void OnOptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SnoozeOption option })
        {
            Picker?.Choose(option);
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => ConfirmCustom();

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
        if (Picker is { } picker && !picker.ConfirmCustom())
        {
            // 問題就地說明；焦點回到時間，修正後可以直接按 Enter
            CustomTime.Focus();
        }
    }
}
