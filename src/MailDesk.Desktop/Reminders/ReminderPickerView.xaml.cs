using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Presentation.Reminders;

namespace MailDesk.Desktop.Reminders;

/// <summary>
/// 提醒的選擇器的檢視（主視窗的覆蓋介面與撰寫檢視的對話框共用）。資料與行為都在 ViewModel；這裡只把點擊與按鍵轉給它，並處理焦點。
/// 開啟時焦點在第一個選項；Esc 由呈現它的一方取消。
/// </summary>
internal sealed partial class ReminderPickerView : UserControl
{
    public ReminderPickerView()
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

    private ReminderPickerViewModel? Picker => DataContext as ReminderPickerViewModel;

    private void OnOptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ReminderOption option })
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
