using System.Windows;
using MailDesk.Presentation.Shell;

namespace MailDesk.Desktop.Shell;

/// <summary>
/// 從設計系統的版面 token 取得外殼在程式中需要的尺寸。版面 token 不隨主題、密度或字級改變，
/// 因此取一次即可；會在執行期改變的 token 一律在 XAML 中以 DynamicResource 參考。
/// </summary>
internal static class LayoutTokens
{
    public static double Get(string key) => (double)Application.Current.FindResource(key);

    public static PaneLimits PaneLimits() => new(
        Get("Md.Layout.FolderPane.Min"),
        Get("Md.Layout.FolderPane.Max"),
        Get("Md.Layout.FolderPane.Default"),
        Get("Md.Layout.ListPane.Min"),
        Get("Md.Layout.ListPane.Max"),
        Get("Md.Layout.ListPane.Default"),
        Get("Md.Layout.ReadingPaneMinHeight"),
        Get("Md.Layout.ListPaneMinHeight"));

    public static LayoutBreakpoints Breakpoints() =>
        new(Get("Md.Layout.Breakpoint.Wide"), Get("Md.Layout.Breakpoint.Medium"));
}
