using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using MailDesk.DesignSystem.Tokens;
using static MailDesk.Gallery.Pages.Foundations.PageParts;

namespace MailDesk.Gallery.Pages.Foundations;

/// <summary>間距階梯、圓角與線條。這些尺寸不隨字級倍率與密度改變。</summary>
[GalleryPage("foundations-spacing", "基礎", "間距與圓角", Order = 120)]
public sealed class SpacingPage : UserControl
{
    public SpacingPage()
    {
        DesignTokens tokens = DesignTokens.Default;
        var root = new StackPanel();
        root.Children.Add(Header("間距與圓角", "元件內部以 4 與 8 為主，區塊之間以 12、16、24 為主；不使用階梯以外的值。"));

        root.Children.Add(Section("間距（Md.Space、Md.Inset）"));
        foreach (double step in tokens.SpaceSteps)
        {
            string name = $"{step:0}";
            var bar = new Rectangle { Height = 16, HorizontalAlignment = HorizontalAlignment.Left };
            bar.SetResourceReference(WidthProperty, $"Md.Space.{name}");
            bar.SetResourceReference(Shape.FillProperty, "Md.Brush.Accent.Fill");
            root.Children.Add(Row($"Md.Space.{name}", $"{name} DIP", bar));
        }

        root.Children.Add(Section("圓角（Md.Radius）"));
        var corners = new WrapPanel();
        foreach (NamedValue radius in tokens.Radius)
        {
            var sample = new Border { Width = 120, Height = 56, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 16, 8) };
            sample.SetResourceReference(Border.CornerRadiusProperty, $"Md.Radius.{radius.Name}");
            sample.SetResourceReference(Border.BackgroundProperty, "Md.Brush.Accent.Subtle");
            sample.SetResourceReference(Border.BorderBrushProperty, "Md.Brush.Accent.Fill");
            var item = new StackPanel { Margin = new Thickness(0, 0, 16, 16) };
            item.Children.Add(sample);
            item.Children.Add(Text($"Md.Radius.{radius.Name}"));
            item.Children.Add(Text($"{radius.Value:0} DIP", "Caption", "Text.Tertiary"));
            corners.Children.Add(item);
        }

        root.Children.Add(corners);

        root.Children.Add(Section("線條（Md.Stroke）"));
        foreach (NamedValue stroke in tokens.Stroke)
        {
            var line = new Rectangle { Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
            line.SetResourceReference(HeightProperty, $"Md.Stroke.{stroke.Name}");
            line.SetResourceReference(Shape.FillProperty, "Md.Brush.Text.Primary");
            root.Children.Add(Row($"Md.Stroke.{stroke.Name}", $"{stroke.Value:0} DIP", line));
        }

        Content = root;
    }

    private static Grid Row(string name, string value, FrameworkElement sample)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        TextBlock label = Text(name);
        TextBlock amount = Text(value, "Body", "Text.Tertiary");
        sample.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(amount, 1);
        Grid.SetColumn(sample, 2);
        row.Children.Add(label);
        row.Children.Add(amount);
        row.Children.Add(sample);
        return row;
    }
}
