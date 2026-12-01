using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using MailDesk.DesignSystem.Tokens;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace MailDesk.Gallery.Pages.Foundations;

/// <summary>三種圖示尺寸下的線條與實心圖示，以及三種頭像尺寸。</summary>
[GalleryPage("foundations-icons", "基礎", "圖示與頭像", Order = 140)]
public sealed class IconsPage : UserControl
{
    private static readonly SymbolRegular[] Symbols =
    [
        SymbolRegular.Mail24, SymbolRegular.Star24, SymbolRegular.Archive24, SymbolRegular.Delete24, SymbolRegular.Flag24,
        SymbolRegular.Attach24, SymbolRegular.ArrowSync24, SymbolRegular.Warning24, SymbolRegular.Folder24, SymbolRegular.Settings24,
    ];

    public IconsPage()
    {
        DesignTokens tokens = DesignTokens.Default;
        var root = new StackPanel();
        root.Children.Add(Header("圖示與頭像", "一般狀態使用線條版，「已啟用」的狀態使用實心版。圖示顏色跟隨所在位置的文字色，次要圖示使用 Text.Tertiary。"));

        foreach (NamedValue size in tokens.Icon)
        {
            root.Children.Add(Section($"Md.Icon.{size.Name}（{size.Value:0} DIP）"));
            root.Children.Add(IconRow(size.Name, filled: false, "Text.Primary", "線條"));
            root.Children.Add(IconRow(size.Name, filled: true, "Text.Primary", "實心"));
            root.Children.Add(IconRow(size.Name, filled: false, "Text.Tertiary", "次要"));
        }

        root.Children.Add(Section("頭像（Md.Avatar）"));
        var avatars = new WrapPanel();
        string[] initials = ["林", "A", "陳", "M"];
        int identity = 1;
        foreach (NamedValue size in tokens.Avatar)
        {
            foreach (string initial in initials)
            {
                avatars.Children.Add(Avatar(size.Name, initial, identity));
                identity = (identity % 8) + 1;
            }
        }

        root.Children.Add(avatars);
        Content = root;
    }

    private static StackPanel IconRow(string size, bool filled, string brush, string label)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        TextBlock caption = Text(label, "Caption", "Text.Tertiary");
        caption.Width = 64;
        caption.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(caption);
        foreach (SymbolRegular symbol in Symbols)
        {
            var icon = new SymbolIcon { Symbol = symbol, Filled = filled, Margin = new Thickness(0, 0, 16, 0) };
            icon.SetResourceReference(FontSizeProperty, $"Md.Icon.{size}");
            icon.SetResourceReference(ForegroundProperty, $"Md.Brush.{brush}");
            row.Children.Add(icon);
        }

        return row;
    }

    private static Grid Avatar(string size, string initial, int identity)
    {
        var avatar = new Grid { Margin = new Thickness(0, 0, 12, 12) };
        avatar.SetResourceReference(WidthProperty, $"Md.Avatar.{size}");
        avatar.SetResourceReference(HeightProperty, $"Md.Avatar.{size}");
        var circle = new Ellipse();
        circle.SetResourceReference(Shape.FillProperty, $"Md.Brush.Identity.{identity}");
        TextBlock text = Text(initial, size == "Small" ? "Caption" : "BodyStrong", "Text.OnIdentity");
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;
        avatar.Children.Add(circle);
        avatar.Children.Add(text);
        return avatar;
    }
}
