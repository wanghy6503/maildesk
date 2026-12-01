using System.Windows;
using System.Windows.Controls;

namespace MailDesk.Gallery.Pages.Foundations;

/// <summary>基礎頁面共用的小元件。所有顏色與字型都以動態資源參考 token，切換外觀設定時即時更新。</summary>
internal static class PageParts
{
    public static TextBlock Text(string text, string style = "Body", string brush = "Text.Primary")
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(FrameworkElement.StyleProperty, $"Md.Text.{style}");
        block.SetResourceReference(TextBlock.ForegroundProperty, $"Md.Brush.{brush}");
        return block;
    }

    /// <summary>頁面標題與說明。</summary>
    public static StackPanel Header(string title, string description)
    {
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 24) };
        header.Children.Add(Text(title, "Title"));
        TextBlock text = Text(description, "Body", "Text.Secondary");
        text.Margin = new Thickness(0, 4, 0, 0);
        header.Children.Add(text);
        return header;
    }

    public static TextBlock Section(string title)
    {
        TextBlock text = Text(title, "Subtitle");
        text.Margin = new Thickness(0, 24, 0, 12);
        return text;
    }

    /// <summary>頁面顯示期間，在外觀設定改變後重新整理只能以程式計算的內容（例如目前的色值與字級）。</summary>
    public static void RefreshOnAppearanceChange(FrameworkElement page, Action refresh)
    {
        void OnChanged(object? sender, EventArgs e) => refresh();
        page.Loaded += (_, _) =>
        {
            App.Theme.Changed += OnChanged;
            refresh();
        };
        page.Unloaded += (_, _) => App.Theme.Changed -= OnChanged;
    }
}
