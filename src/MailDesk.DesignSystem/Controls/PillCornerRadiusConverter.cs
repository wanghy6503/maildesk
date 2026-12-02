using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 由元素的寬與高算出膠囊形的圓角：短邊的一半。
/// </summary>
/// <remarks>
/// WPF 的 Border 會把過大的圓角在水平與垂直方向各自縮到邊長的一半，非正方形的元素因此變成橢圓，
/// 不是兩端半圓的膠囊；Pill 圓角的元件以這個轉換器繫結自己的 ActualWidth 與 ActualHeight。
/// <code>
/// &lt;Border.CornerRadius&gt;
///   &lt;MultiBinding Converter="{x:Static md:PillCornerRadiusConverter.Instance}"&gt;
///     &lt;Binding Path="ActualWidth" RelativeSource="{RelativeSource Self}" /&gt;
///     &lt;Binding Path="ActualHeight" RelativeSource="{RelativeSource Self}" /&gt;
///   &lt;/MultiBinding&gt;
/// &lt;/Border.CornerRadius&gt;
/// </code>
/// </remarks>
public sealed class PillCornerRadiusConverter : IMultiValueConverter
{
    public static PillCornerRadiusConverter Instance { get; } = new();

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(values);
        double shortSide = values.OfType<double>().DefaultIfEmpty(0).Min();
        return new CornerRadius(double.IsFinite(shortSide) ? shortSide / 2 : 0);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
