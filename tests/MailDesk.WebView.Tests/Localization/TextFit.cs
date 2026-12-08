using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.WebView.Tests.Localization;

/// <summary>
/// 檢查一棵已經排版的視覺樹中的文字是否放得下：每個顯示中的 <see cref="TextBlock"/> 以相同的字型量出文字在
/// 無限寬度下需要的寬度，與排版給它的寬度比較；不換行而放不下的是被截斷，換行而高度不夠的是被裁掉，
/// 文字的範圍超出某個裁切中的上層元素也是被裁掉。刻意截斷並以工具提示提供全文的文字（例如清單中的長名稱）不算。
/// 假語系下另外列出沒有方括號的文字：那是沒有經過資源檔的文字。
/// </summary>
internal static class TextFit
{
    // 版面捨入與字型度量的誤差
    private const double Tolerance = 1.5;

    // 每個介面文化各一份設計系統的字典（只在介面執行緒上使用）
    private static readonly Dictionary<string, ResourceDictionary> DesignSystemByCulture = new(StringComparer.Ordinal);

    /// <summary>在視窗外顯示一個不取得焦點、不出現在工作列的視窗，並等版面與繫結完成。</summary>
    public static async Task ShowOffscreenAsync(Window window)
    {
        // 設計系統範本中以 x:Static 取得的文字在範本第一次載入時決定、之後所有執行個體共用；應用程式層級的那一份字典
        // 可能已經在同一個測試程序中以其他文化載入過。視窗自己合併一份以目前文化載入的設計系統字典，樣式與範本先從這裡找起，
        // 應用程式的資源（主題服務也在用）不受影響。應用程式在啟動時就決定介面文化，沒有這個問題
        string culture = CultureInfo.CurrentUICulture.Name;
        if (!DesignSystemByCulture.TryGetValue(culture, out ResourceDictionary? designSystem))
        {
            designSystem = new ResourceDictionary { Source = new Uri(ThemeService.EntryDictionaryUri) };
            DesignSystemByCulture[culture] = designSystem;
        }

        window.Resources.MergedDictionaries.Add(designSystem);

        // 檢視載入時的焦點要求會啟用視窗而搶走使用者的前景：在作業系統層級停用它，版面與文字不受影響
        Accessibility.AuditHost.KeepInactive(window);
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20000;
        window.Top = -20000;
        window.Show();
        await SettleAsync();
    }

    /// <summary>以指定的大小（裝置獨立單位）在無框的視窗中排版一個檢視。</summary>
    public static Window Host(FrameworkElement view, double width, double height) => new()
    {
        WindowStyle = WindowStyle.None,
        ResizeMode = ResizeMode.NoResize,
        Width = width,
        Height = height,
        Content = view,
    };

    public static async Task SettleAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    /// <summary>檢查 <paramref name="root"/> 之下的所有文字；結果的每一行以 <paramref name="context"/> 開頭。</summary>
    public static TextFitReport Inspect(Visual root, string context)
    {
        var report = new TextFitReport();
        foreach (TextBlock text in Descendants(root).OfType<TextBlock>())
        {
            string content = text.Text;
            if (string.IsNullOrWhiteSpace(content) || !IsShown(text, root))
            {
                continue;
            }

            report.Shown++;
            if (content.Any(character => character is >= '\u4E00' and <= '\u9FFF'))
            {
                report.Chinese++;
            }

            if (content.Contains('[', StringComparison.Ordinal))
            {
                report.Bracketed++;
            }
            else if (content.Any(char.IsLetter))
            {
                report.Unbracketed.Add($"{context}: {Describe(text)} \"{content}\"");
            }

            if (Problem(text, root) is { } problem)
            {
                if (text.TextTrimming != TextTrimming.None && HasToolTip(text, root))
                {
                    report.TrimmedWithToolTip++;
                }
                else
                {
                    report.Truncated.Add($"{context}: {Describe(text)} \"{content}\" {problem}");
                }
            }
        }

        return report;
    }

    private static string? Problem(TextBlock text, Visual root)
    {
        double available = text.ActualWidth - text.Padding.Left - text.Padding.Right;
        FormattedText formatted = Format(text);
        if (text.TextWrapping == TextWrapping.NoWrap)
        {
            double needed = formatted.WidthIncludingTrailingWhitespace;
            if (needed > available + Tolerance)
            {
                return $"needs {needed:0} but has {available:0}";
            }
        }
        else
        {
            // 以行數比較：樣式可能指定固定的行高，量出的高度與實際排版的高度不同
            double single = formatted.Height;
            formatted.MaxTextWidth = Math.Max(1, available + Tolerance);
            int needed = (int)Math.Round(formatted.Height / single);
            double lineHeight = double.IsNaN(text.LineHeight) ? single : text.LineHeight;
            int lines = (int)Math.Floor((text.ActualHeight - text.Padding.Top - text.Padding.Bottom + Tolerance) / lineHeight);
            if (needed > Math.Max(lines, 1))
            {
                return $"wraps to {needed} lines but has room for {lines}";
            }
        }

        // 文字本身的高度被固定（或上層給的高度不夠）：元素保留完整的大小，超出的部分由版面裁掉
        if (LayoutInformation.GetLayoutClip(text) is { } own && !own.IsEmpty() && own.Bounds.Height < text.RenderSize.Height - Tolerance)
        {
            return $"is cut to {own.Bounds.Height:0} of {text.RenderSize.Height:0} high";
        }

        // 排版給的寬度足夠，但上層元素比它窄而把它裁掉（例如固定寬度的按鈕）
        Rect bounds = text.TransformToAncestor(root).TransformBounds(new Rect(text.RenderSize));
        for (DependencyObject? node = text; node is not null && !ReferenceEquals(node, root); node = VisualTreeHelper.GetParent(node))
        {
            if (node is ScrollContentPresenter)
            {
                // 可以捲動的內容不算被裁掉
                return null;
            }

            if (node is not FrameworkElement element)
            {
                continue;
            }

            Geometry? clip = LayoutInformation.GetLayoutClip(element) ?? (element.ClipToBounds ? new RectangleGeometry(new Rect(element.RenderSize)) : null);
            if (clip is null || clip.IsEmpty())
            {
                continue;
            }

            Rect visible = element.TransformToAncestor(root).TransformBounds(clip.Bounds);
            if (bounds.Left < visible.Left - Tolerance || bounds.Right > visible.Right + Tolerance)
            {
                return $"is clipped by {element.GetType().Name} to {visible.Width:0} of {bounds.Width:0}";
            }
        }

        return null;
    }

    private static FormattedText Format(TextBlock text) => new(
        text.Text,
        CultureInfo.CurrentUICulture,
        text.FlowDirection,
        new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
        text.FontSize,
        Brushes.Black,
        null,
        TextOptions.GetTextFormattingMode(text),
        VisualTreeHelper.GetDpi(text).PixelsPerDip);

    /// <summary>這個元素與它到根的每個上層都是顯示的（視窗外顯示的視窗中 IsVisible 仍然正確，但沒有顯示的檢視不是）。</summary>
    private static bool IsShown(FrameworkElement element, Visual root)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0)
        {
            return false;
        }

        for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: not Visibility.Visible } or UIElement { Opacity: 0 })
            {
                return false;
            }

            if (ReferenceEquals(node, root))
            {
                break;
            }
        }

        return true;
    }

    private static bool HasToolTip(FrameworkElement element, Visual root)
    {
        int levels = 0;
        for (DependencyObject? node = element; node is not null && levels < 6; node = VisualTreeHelper.GetParent(node), levels++)
        {
            if (node is FrameworkElement { ToolTip: not null })
            {
                return true;
            }

            if (ReferenceEquals(node, root))
            {
                break;
            }
        }

        return false;
    }

    /// <summary>元素的型別與最近的上層自動化識別碼，方便在 XAML 中找到它。</summary>
    private static string Describe(FrameworkElement element)
    {
        for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            string id = System.Windows.Automation.AutomationProperties.GetAutomationId(node);
            if (!string.IsNullOrEmpty(id))
            {
                return $"{element.GetType().Name} in {id}";
            }

            if (node is FrameworkElement { Name.Length: > 0 } named)
            {
                return $"{element.GetType().Name} in #{named.Name}";
            }
        }

        return element.GetType().Name;
    }

    public static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (DependencyObject descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }
}

internal sealed class TextFitReport
{
    public int Shown { get; set; }

    public int Bracketed { get; set; }

    public int Chinese { get; set; }

    public int TrimmedWithToolTip { get; set; }

    public List<string> Truncated { get; } = [];

    public List<string> Unbracketed { get; } = [];

    public void Add(TextFitReport other)
    {
        Shown += other.Shown;
        Bracketed += other.Bracketed;
        Chinese += other.Chinese;
        TrimmedWithToolTip += other.TrimmedWithToolTip;
        Truncated.AddRange(other.Truncated);
        Unbracketed.AddRange(other.Unbracketed);
    }
}
