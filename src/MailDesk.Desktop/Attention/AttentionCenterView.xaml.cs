using System.Windows.Controls;
using System.Windows.Input;
using MailDesk.Presentation.Attention;

namespace MailDesk.Desktop.Attention;

/// <summary>需要處理中心的檢視；資料內容是 <see cref="AttentionCenterViewModel"/>。</summary>
internal sealed partial class AttentionCenterView : UserControl
{
    public AttentionCenterView()
    {
        InitializeComponent();
    }

    /// <summary>焦點在清單的一列（不是列中的按鈕）時，Enter 執行那一列的主要動作。</summary>
    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter
            || e.OriginalSource is not ListBoxItem { DataContext: AttentionRowViewModel row }
            || DataContext is not AttentionCenterViewModel center)
        {
            return;
        }

        center.Invoke(row);
        e.Handled = true;
    }
}
