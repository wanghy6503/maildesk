using System.Globalization;
using System.Windows.Data;
using Wpf.Ui.Controls;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 把以字串提供的圖示名稱（例如 <c>Archive20</c>）對應到 WPF-UI 的符號列舉；名稱不存在或空白時不顯示圖示。
/// </summary>
public sealed class SymbolNameConverter : IValueConverter
{
    /// <summary>樣板以 <c>x:Static</c> 參考這個執行個體，不必在每個資源字典宣告。</summary>
    public static SymbolNameConverter Instance { get; } = new();

    public static SymbolRegular ToSymbol(string? name) =>
        Enum.TryParse(name, ignoreCase: false, out SymbolRegular symbol) ? symbol : SymbolRegular.Empty;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => ToSymbol(value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
