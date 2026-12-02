using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using MailDesk.DesignSystem.Controls;
using MailDesk.DesignSystem.Interaction;
using static MailDesk.Gallery.Pages.Controls.ControlParts;
using static MailDesk.Gallery.Pages.Controls.StateTable;
using static MailDesk.Gallery.Pages.Foundations.PageParts;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>窗格分隔線的兩種方向與狀態。</summary>
[GalleryPage("controls-pane-splitter", "基礎控制項", "窗格分隔線", Order = 270)]
public sealed class PaneSplitterPage : UserControl
{
    public PaneSplitterPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header(
            "窗格分隔線",
            "視覺上 1 DIP，可操作的範圍 8 DIP。可以用鍵盤取得焦點：方向鍵每次 16 DIP，Home／End 到最小與最大值，Enter 或雙擊恢復預設值；輔助技術讀得到目前的值與範圍。"));

        root.Children.Add(Section("垂直（調整左側窗格的寬度）"));
        root.Children.Add(Row(
            Labeled("一般", Vertical(InteractionPreview.None)),
            Labeled("滑過", Vertical(InteractionPreview.Hover)),
            Labeled("鍵盤焦點", Vertical(InteractionPreview.Focus))));

        root.Children.Add(Section("水平（調整上方窗格的高度）"));
        root.Children.Add(Row(
            Labeled("一般", Horizontal(InteractionPreview.None)),
            Labeled("滑過", Horizontal(InteractionPreview.Hover)),
            Labeled("鍵盤焦點", Horizontal(InteractionPreview.Focus))));
        root.Children.Add(Note("窗格中的數字是分隔線回報的目前值與範圍（最小 120、最大 200、預設 160）。每個例子都可以實際拖曳或用鍵盤調整。"));

        Content = root;
    }

    private static Grid Vertical(InteractionPreview preview)
    {
        PaneSplitter splitter = Splitter(Orientation.Vertical, "調整資料夾窗格的寬度", preview);
        var grid = new Grid { Width = 300, Height = 140 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Border pane = Pane(splitter);
        pane.SetBinding(WidthProperty, new Binding(nameof(PaneSplitter.Value)) { Source = splitter });
        grid.Children.Add(pane);

        // 分隔線疊在接縫上：可操作範圍的中線對齊窗格的邊界
        splitter.Margin = new Thickness(-4, 0, 0, 0);
        splitter.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(splitter, 1);
        grid.Children.Add(splitter);
        return grid;
    }

    private static Grid Horizontal(InteractionPreview preview)
    {
        PaneSplitter splitter = Splitter(Orientation.Horizontal, "調整清單窗格的高度", preview);
        var grid = new Grid { Width = 300, Height = 260 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Border pane = Pane(splitter);
        pane.SetBinding(HeightProperty, new Binding(nameof(PaneSplitter.Value)) { Source = splitter });
        grid.Children.Add(pane);
        splitter.Margin = new Thickness(0, -4, 0, 0);
        splitter.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(splitter, 1);
        grid.Children.Add(splitter);
        return grid;
    }

    private static PaneSplitter Splitter(Orientation orientation, string name, InteractionPreview preview)
    {
        var splitter = new PaneSplitter { Orientation = orientation, Minimum = 120, Maximum = 200, DefaultValue = 160, Value = 160 };
        AutomationProperties.SetName(splitter, name);
        InteractionState.SetPreview(splitter, preview);
        return splitter;
    }

    private static Border Pane(PaneSplitter splitter)
    {
        TextBlock value = Text("", "Caption", "Text.Secondary");
        value.Margin = new Thickness(8);
        value.SetBinding(TextBlock.TextProperty, new MultiBinding
        {
            Converter = new RangeText(),
            Bindings =
            {
                new Binding(nameof(PaneSplitter.Value)) { Source = splitter },
                new Binding(nameof(PaneSplitter.Minimum)) { Source = splitter },
                new Binding(nameof(PaneSplitter.Maximum)) { Source = splitter },
            },
        });
        var pane = new Border { Child = value };
        pane.SetResourceReference(Border.BackgroundProperty, "Md.Brush.Surface.Subtle");
        return pane;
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

    private sealed class RangeText : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
            string.Format(CultureInfo.CurrentCulture, "{0:0}（{1:0}–{2:0}）", values[0], values[1], values[2]);

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
