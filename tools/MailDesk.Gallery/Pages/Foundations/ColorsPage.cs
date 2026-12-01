using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Theming;
using MailDesk.DesignSystem.Tokens;
using static MailDesk.Gallery.Pages.Foundations.PageParts;

namespace MailDesk.Gallery.Pages.Foundations;

/// <summary>每個色彩 token 的色票、名稱與目前的實際色值，以及每個前景在所有配對中的最低對比。</summary>
[GalleryPage("foundations-colors", "基礎", "色彩", Order = 100)]
public sealed class ColorsPage : UserControl
{
    private readonly Dictionary<string, TextBlock> _values = [];
    private readonly TextBlock _summary;
    private readonly Grid _contrast = new();

    public ColorsPage()
    {
        DesignTokens tokens = DesignTokens.Default;
        var root = new StackPanel();
        root.Children.Add(Header("色彩", "色票直接使用 Md.Brush 資源；色值是目前實際生效的值，包含調整後的系統強調色與高對比的系統色。"));
        _summary = Text("", "BodyStrong");
        root.Children.Add(_summary);

        foreach (IGrouping<string, ColorToken> group in tokens.Colors.GroupBy(token => token.Name.Split('.')[0]))
        {
            root.Children.Add(Section(group.Key));
            var swatches = new WrapPanel();
            foreach (ColorToken token in group)
            {
                swatches.Children.Add(Swatch(token.Name));
            }

            root.Children.Add(swatches);
        }

        root.Children.Add(Section("每個前景的最低對比（所有背景與狀態圖層的組合）"));
        foreach (GridLength width in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
        {
            _contrast.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }

        root.Children.Add(_contrast);
        Content = root;
        RefreshOnAppearanceChange(this, Refresh);
    }

    private DockPanel Swatch(string name)
    {
        var chip = new Border
        {
            Width = 56,
            Height = 36,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        chip.SetResourceReference(Border.BackgroundProperty, $"Md.Brush.{name}");
        chip.SetResourceReference(Border.BorderBrushProperty, "Md.Brush.Border.Default");
        chip.SetResourceReference(Border.CornerRadiusProperty, "Md.Radius.Control");

        var label = new StackPanel();
        label.Children.Add(Text(name));
        TextBlock value = Text("", "Caption", "Text.Secondary");
        _values[name] = value;
        label.Children.Add(value);

        var row = new DockPanel { Width = 320, Margin = new Thickness(0, 0, 16, 12) };
        DockPanel.SetDock(chip, Dock.Left);
        row.Children.Add(chip);
        row.Children.Add(label);
        return row;
    }

    private void Refresh()
    {
        ThemeService theme = App.Theme;
        DesignTokens tokens = DesignTokens.Default;
        _summary.Text = theme.Variant switch
        {
            ThemeVariant.Light => "淺色主題",
            ThemeVariant.Dark => "深色主題",
            _ => "高對比主題（Windows 系統色）",
        } + (theme.Settings.Accent == AccentSource.System && theme.Variant != ThemeVariant.HighContrast ? "・系統強調色（已調整）" : "・MailDesk 藍");

        foreach (ColorToken token in tokens.Colors)
        {
            string value = ColorMath.ToXaml(theme.Colors[token.Name]);
            _values[token.Name].Text = theme.Variant == ThemeVariant.HighContrast && !ColorMath.IsColorLiteral(token.HighContrast)
                ? $"{token.HighContrast}・{value}"
                : value;
        }

        _contrast.Children.Clear();
        _contrast.RowDefinitions.Clear();
        AddRow(0, "前景", "門檻", "最低值", "發生在", "結果", header: true);
        int row = 1;
        foreach (IGrouping<string, ContrastResult> results in ContrastEvaluator.Evaluate(tokens, theme.Colors).GroupBy(result => result.Foreground))
        {
            ContrastResult lowest = results.MinBy(result => result.Ratio)!;
            AddRow(
                row++,
                results.Key,
                $"{lowest.Minimum:0.0}",
                $"{lowest.Ratio:0.00}",
                lowest.Background + (lowest.Overlay is null ? "" : $" + {lowest.Overlay}"),
                lowest.Passes ? "通過" : "未通過",
                header: false);
        }
    }

    private void AddRow(int row, string foreground, string minimum, string ratio, string where, string verdict, bool header)
    {
        _contrast.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string style = header ? "BodyStrong" : "Body";
        string[] cells = [foreground, minimum, ratio, where, verdict];
        for (int column = 0; column < cells.Length; column++)
        {
            TextBlock cell = Text(cells[column], style, header ? "Text.Secondary" : verdict == "未通過" ? "Status.Danger.Text" : "Text.Primary");
            cell.Margin = new Thickness(0, 0, 24, 8);
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, column);
            _contrast.Children.Add(cell);
        }
    }
}
