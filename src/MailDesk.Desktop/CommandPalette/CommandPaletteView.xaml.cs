using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace MailDesk.Desktop.CommandPalette;

/// <summary>命令面板的檢視。資料與行為都在 ViewModel；這裡只處理焦點與捲動。</summary>
internal sealed partial class CommandPaletteView : UserControl
{
    public CommandPaletteView()
    {
        InitializeComponent();

        // 面板出現時讓篩選框取得焦點，使用者可以直接輸入
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                Dispatcher.BeginInvoke(() => Keyboard.Focus(FilterBox), DispatcherPriority.Input);
            }
        };

        // 以鍵盤移動選取時，讓選到的命令保持在可見範圍內
        CommandList.SelectionChanged += (_, _) =>
        {
            if (CommandList.SelectedItem is { } selected)
            {
                CommandList.ScrollIntoView(selected);
            }
        };
    }
}
