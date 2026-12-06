using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Presentation.Search;

namespace MailDesk.Desktop.Search;

/// <summary>重新命名已儲存的搜尋。資料與行為都在 ViewModel；這裡只處理焦點與 Enter。</summary>
internal sealed partial class SavedSearchNameView : UserControl
{
    public SavedSearchNameView()
    {
        InitializeComponent();

        // 出現時讓輸入框取得焦點並選取全部文字，可以直接輸入新的名稱
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                Dispatcher.BeginInvoke(
                    () =>
                    {
                        Keyboard.Focus(NameBox);
                        NameBox.SelectAll();
                    },
                    DispatcherPriority.Input);
            }
        };
    }

    private void OnNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is SavedSearchNameViewModel dialog)
        {
            dialog.Submit();
            e.Handled = true;
        }
    }
}
