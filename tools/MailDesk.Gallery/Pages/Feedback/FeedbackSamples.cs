using System.Windows;
using System.Windows.Controls;

namespace MailDesk.Gallery.Pages.Feedback;

/// <summary>回饋元件頁面共用的示意內容。</summary>
internal static class FeedbackSamples
{
    /// <summary>對話框背後的示意內容：幾列像郵件清單的文字，用來看出遮罩的效果。</summary>
    public static FrameworkElement Backdrop()
    {
        var list = new StackPanel { Margin = new Thickness(16) };
        foreach ((string sender, string subject) in new[]
        {
            ("王小明", "第三季預算審查會議紀錄"),
            ("林雅婷", "回覆：供應商報價比較"),
            ("陳志豪", "下週出差行程確認"),
            ("張美玲", "專案進度更新與待辦事項"),
            ("系統通知", "您的密碼將於 7 天後到期"),
        })
        {
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            row.Children.Add(Text(sender, "BodyStrong", "Text.Primary"));
            row.Children.Add(Text(subject, "Body", "Text.Secondary"));
            list.Children.Add(row);
        }

        var surface = new Border { Child = list, BorderThickness = new Thickness(1) };
        surface.SetResourceReference(Border.BackgroundProperty, "Md.Brush.Surface.Content");
        surface.SetResourceReference(Border.BorderBrushProperty, "Md.Brush.Border.Default");
        return surface;
    }

    public static TextBlock Text(string text, string style, string brush)
    {
        var block = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
        block.SetResourceReference(FrameworkElement.StyleProperty, $"Md.Text.{style}");
        block.SetResourceReference(TextBlock.ForegroundProperty, $"Md.Brush.{brush}");
        return block;
    }
}
