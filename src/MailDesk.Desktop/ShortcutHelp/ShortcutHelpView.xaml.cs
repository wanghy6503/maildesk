using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace MailDesk.Desktop.ShortcutHelp;

/// <summary>快捷鍵速查的檢視。資料在 ViewModel；這裡只處理焦點。</summary>
internal sealed partial class ShortcutHelpView : UserControl
{
    public ShortcutHelpView()
    {
        InitializeComponent();

        // 速查出現時讓捲動區取得焦點，可以直接以鍵盤捲動
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                Dispatcher.BeginInvoke(() => Keyboard.Focus(Scroller), DispatcherPriority.Input);
            }
        };
    }
}
