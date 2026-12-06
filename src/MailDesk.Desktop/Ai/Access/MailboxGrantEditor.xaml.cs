using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace MailDesk.Desktop.Ai.Access;

/// <summary>
/// 信箱存取授權的編輯控制項；資料與動作都在 <c>MailboxGrantEditorViewModel</c>。助手的「設定存取範圍」對話框與 MCP 的設定分頁共用它，
/// 放進去之後由宿主決定何時保存。
/// </summary>
internal sealed partial class MailboxGrantEditor : UserControl
{
    public MailboxGrantEditor()
    {
        InitializeComponent();
    }
}

/// <summary>資料夾在樹中的深度換成左側的縮排。</summary>
internal sealed class DepthIndentConverter : IValueConverter
{
    private const double IndentPerLevel = 20;

    public static DepthIndentConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        new Thickness(value is int depth && depth > 0 ? depth * IndentPerLevel : 0, 2, 0, 2);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
