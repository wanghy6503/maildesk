using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Tokens;
using static MailDesk.Gallery.Pages.Foundations.PageParts;

namespace MailDesk.Gallery.Pages.Foundations;

/// <summary>隨密度改變的每一項尺寸。色塊的高度直接參考 Md.Density 資源，切換密度時即時改變。</summary>
[GalleryPage("foundations-density", "基礎", "密度", Order = 130)]
public sealed class DensityPage : UserControl
{
    private readonly Dictionary<string, TextBlock> _values = [];

    public DensityPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("密度", "密度改變最小高度與內距，不改變字級。所有高度都是最小高度，較大的文字可以把元件撐高。"));

        foreach (NamedValue value in DesignTokens.Default.Densities[0].Values)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(Text($"Md.Density.{value.Name}"));
            TextBlock amount = Text("", "Caption", "Text.Tertiary");
            _values[value.Name] = amount;
            label.Children.Add(amount);

            var bar = new Border { Width = 320, HorizontalAlignment = HorizontalAlignment.Left, BorderThickness = new Thickness(1) };
            bar.SetResourceReference(HeightProperty, $"Md.Density.{value.Name}");
            bar.SetResourceReference(Border.BackgroundProperty, "Md.Brush.Accent.Subtle");
            bar.SetResourceReference(Border.BorderBrushProperty, "Md.Brush.Accent.Fill");
            Grid.SetColumn(bar, 1);
            row.Children.Add(label);
            row.Children.Add(bar);
            root.Children.Add(row);
        }

        Content = root;
        RefreshOnAppearanceChange(this, Refresh);
    }

    private void Refresh()
    {
        string current = App.Theme.Settings.Density == DesignSystem.Theming.Density.Compact ? "緊密" : "標準";
        foreach ((string name, TextBlock text) in _values)
        {
            text.Text = $"{current}：{(double)FindResource($"Md.Density.{name}"):0} DIP";
        }
    }
}
