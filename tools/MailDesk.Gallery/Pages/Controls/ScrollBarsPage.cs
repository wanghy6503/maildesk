using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Interaction;
using static MailDesk.Gallery.Pages.Controls.ControlParts;
using static MailDesk.Gallery.Pages.Controls.StateTable;
using static MailDesk.Gallery.Pages.Foundations.PageParts;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>捲軸靜止與指標接近時的樣子。</summary>
[GalleryPage("controls-scrollbars", "基礎控制項", "捲軸", Order = 240)]
public sealed class ScrollBarsPage : UserControl
{
    public ScrollBarsPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("捲軸", "靜止時是貼在邊緣的細線，指標進入捲軸的感應範圍時展開並顯示軌道。內容延伸到捲軸下方，捲軸不佔用內容寬度。"));

        root.Children.Add(Row(
            Labeled("靜止", Scroller(InteractionPreview.None)),
            Labeled("指標接近（展開）", Scroller(InteractionPreview.Hover)),
            Labeled("可以實際操作", Scroller(InteractionPreview.None))));
        root.Children.Add(Note("每一列文字都延伸到捲軸下方：比較三個區塊，文字的右緣位置相同。"));

        Content = root;
    }

    private static ScrollViewer Scroller(InteractionPreview preview)
    {
        var lines = new StackPanel();
        for (int i = 1; i <= 30; i++)
        {
            var line = new Border { Padding = new Thickness(12, 4, 0, 4) };
            line.SetResourceReference(Border.BackgroundProperty, i % 2 == 0 ? "Md.Brush.Surface.Subtle" : "Md.Brush.Surface.Content");
            line.Child = Text($"第 {i} 封郵件的主旨，長度足以延伸到捲軸下方", "Body");
            lines.Children.Add(line);
        }

        var scroller = new ScrollViewer
        {
            Width = 300,
            Height = 240,
            Content = lines,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        InteractionState.SetPreview(scroller, preview);
        return scroller;
    }

    private static StackPanel Labeled(string label, FrameworkElement content)
    {
        var panel = new StackPanel();
        panel.Children.Add(Text(label, "Caption", "Text.Secondary"));
        var frame = new Border { Child = content, BorderThickness = new Thickness(1), Margin = new Thickness(0, 8, 0, 0) };
        frame.SetResourceReference(Border.BorderBrushProperty, "Md.Brush.Border.Default");
        panel.Children.Add(frame);
        return panel;
    }
}
