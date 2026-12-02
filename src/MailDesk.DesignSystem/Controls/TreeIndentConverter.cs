using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 依樹狀項目的層級算出內容的左側縮排。樹狀項目的列橫跨整個寬度（選取底色才能對齊），
/// 所以縮排加在列的內容上，而不是加在子項目的容器上。
/// </summary>
internal sealed class TreeIndentConverter : IValueConverter
{
    /// <summary>每一層的縮排寬度。</summary>
    public double Step { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        int depth = 0;
        for (ItemsControl? parent = ItemsControl.ItemsControlFromItemContainer(value as DependencyObject);
             parent is TreeViewItem item;
             parent = ItemsControl.ItemsControlFromItemContainer(item))
        {
            depth++;
        }

        return new Thickness(depth * Step, 0, 0, 0);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
