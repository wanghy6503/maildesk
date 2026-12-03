using System.Globalization;
using System.Windows;
using System.Windows.Data;
using MailDesk.Presentation.Accounts;

namespace MailDesk.Desktop.Accounts;

/// <summary>
/// 精靈的步驟是參數列出的步驟之一時顯示。參數以 <c>|</c> 分隔步驟的名稱，例如 <c>AppPassword|ManualSettings</c>。
/// </summary>
internal sealed class StepVisibilityConverter : IValueConverter
{
    public static StepVisibilityConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is AccountWizardStep step && parameter is string steps && steps.Split('|').Contains(step.ToString(), StringComparer.Ordinal)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>伺服器的檢查狀態是參數指定的狀態時顯示。</summary>
internal sealed class CheckStatusVisibilityConverter : IValueConverter
{
    public static CheckStatusVisibilityConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ServerCheckStatus status && parameter is string expected && string.Equals(status.ToString(), expected, StringComparison.Ordinal)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
