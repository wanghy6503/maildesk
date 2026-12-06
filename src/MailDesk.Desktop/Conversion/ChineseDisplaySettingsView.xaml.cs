using System.Windows.Controls;

namespace MailDesk.Desktop.Conversion;

/// <summary>設定飛出視窗中的「閱讀與中文顯示」；內容全部以繫結呈現 <c>ChineseDisplaySettingsViewModel</c>。</summary>
internal sealed partial class ChineseDisplaySettingsView : UserControl
{
    public ChineseDisplaySettingsView() => InitializeComponent();
}
