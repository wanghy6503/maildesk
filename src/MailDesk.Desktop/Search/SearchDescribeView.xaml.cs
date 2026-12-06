using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Presentation.Search;

namespace MailDesk.Desktop.Search;

/// <summary>以描述搜尋的對話框。資料與行為都在 ViewModel；這裡只處理焦點與 Enter。</summary>
internal sealed partial class SearchDescribeView : UserControl
{
    public SearchDescribeView()
    {
        InitializeComponent();

        // 出現時讓描述的輸入框取得焦點並選取全部文字：可以直接輸入新的描述，也可以修改上次的描述
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                Dispatcher.BeginInvoke(
                    () =>
                    {
                        Keyboard.Focus(DescriptionBox);
                        DescriptionBox.SelectAll();
                    },
                    DispatcherPriority.Input);
            }
        };
    }

    // 組字中的 Enter 以 ImeProcessed 送達，屬於輸入法，不會轉換
    private void OnDescriptionKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is SearchDescribeViewModel dialog)
        {
            dialog.Convert();
            e.Handled = true;
        }
    }
}
