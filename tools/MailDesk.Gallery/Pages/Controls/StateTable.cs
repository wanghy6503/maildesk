using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Interaction;
using static MailDesk.Gallery.Pages.Foundations.PageParts;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>表格的一欄：一種狀態，以及把一個新建立的控制項放進這個狀態的方法。</summary>
internal sealed record StateColumn(string Header, Action<FrameworkElement> Apply);

/// <summary>表格的一列：一個變體。</summary>
internal sealed record VariantRow(string Label, Func<FrameworkElement> Create)
{
    /// <summary>不適用於這個變體的狀態欄（以欄的標題表示）。</summary>
    public string[] Skip { get; init; } = [];

    /// <summary>狀態要套用在哪個元素上；預設是建立出來的元素本身（例如選單項目放在浮動表面裡時，指向其中的項目）。</summary>
    public Func<FrameworkElement, FrameworkElement>? Target { get; init; }

    /// <summary>滑過、按下與鍵盤焦點要強制顯示在哪個元素上；預設與 <see cref="Target"/> 相同，例如分割按鈕的右側部分則另外指定。</summary>
    public Func<FrameworkElement, FrameworkElement>? PreviewTarget { get; init; }
}

/// <summary>
/// 控制項頁面的狀態表格：列是變體，欄是狀態。每一格都是一個新建立的控制項，
/// 滑過、按下與鍵盤焦點以 <see cref="InteractionState.Preview"/> 強制顯示，所以靜態截圖就能逐狀態審查。
/// </summary>
internal static class StateTable
{
    public const string UnavailableReason = "請先新增一個帳號";

    public static StateColumn Normal { get; } = new("一般", _ => { });

    public static StateColumn Hover { get; } = new("滑過", element => InteractionState.SetPreview(element, InteractionPreview.Hover));

    public static StateColumn Pressed { get; } = new("按下", element => InteractionState.SetPreview(element, InteractionPreview.Hover | InteractionPreview.Pressed));

    public static StateColumn KeyboardFocus { get; } = new("鍵盤焦點", element => InteractionState.SetPreview(element, InteractionPreview.Focus));

    public static StateColumn Disabled { get; } = new("停用", element => element.IsEnabled = false);

    public static StateColumn Unavailable { get; } = new("不可用加原因", element => Availability.SetReason(element, UnavailableReason));

    // 最大字級時一張表格仍然放得進頁面的寬度；狀態較多時分成上下幾張表格
    private const int ColumnsPerTable = 4;

    public static FrameworkElement Build(IReadOnlyList<StateColumn> columns, IReadOnlyList<VariantRow> rows)
    {
        var tables = new StackPanel();
        foreach (StateColumn[] chunk in columns.Chunk(ColumnsPerTable))
        {
            tables.Children.Add(BuildTable(chunk, rows));
        }

        return tables;
    }

    private static Grid BuildTable(StateColumn[] columns, IReadOnlyList<VariantRow> rows)
    {
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foreach (StateColumn _ in columns)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int c = 0; c < columns.Length; c++)
        {
            Place(grid, Text(columns[c].Header, "Caption", "Text.Secondary"), 0, c + 1);
        }

        for (int r = 0; r < rows.Count; r++)
        {
            VariantRow row = rows[r];
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TextBlock label = Text(row.Label, "Body", "Text.Secondary");
            label.VerticalAlignment = VerticalAlignment.Center;
            label.MaxWidth = 140;
            Place(grid, label, r + 1, 0);

            for (int c = 0; c < columns.Length; c++)
            {
                if (row.Skip.Contains(columns[c].Header))
                {
                    TextBlock none = Text("—", "Body", "Text.Tertiary");
                    none.VerticalAlignment = VerticalAlignment.Center;
                    Place(grid, none, r + 1, c + 1);
                    continue;
                }

                FrameworkElement element = row.Create();
                bool preview = columns[c] == Hover || columns[c] == Pressed || columns[c] == KeyboardFocus;
                Func<FrameworkElement, FrameworkElement>? target = preview ? row.PreviewTarget ?? row.Target : row.Target;
                columns[c].Apply(target is null ? element : target(element));
                Place(grid, Cell(element), r + 1, c + 1);
            }
        }

        return grid;
    }

    /// <summary>沿用 WPF-UI 樣板而無法強制顯示的狀態，在頁面上說明。</summary>
    public static TextBlock RealInputOnly(string states) =>
        Note($"{states}：此狀態需以滑鼠實際操作檢視。");

    public static TextBlock Note(string text)
    {
        TextBlock note = Text(text, "BodySmall", "Text.Secondary");
        note.Margin = new Thickness(0, 8, 0, 0);
        return note;
    }

    private static StackPanel Cell(FrameworkElement element)
    {
        // 留出焦點框向外擴張的空間
        var cell = new StackPanel { Margin = new Thickness(8, 12, 8, 12), VerticalAlignment = VerticalAlignment.Center };
        cell.Children.Add(element);
        if (FindReason(element) is { Length: > 0 } reason)
        {
            TextBlock caption = Text($"原因：{reason}", "Caption", "Text.Tertiary");
            caption.Margin = new Thickness(0, 4, 0, 0);
            caption.MaxWidth = 120;
            cell.Children.Add(caption);
        }

        return cell;
    }

    private static string? FindReason(DependencyObject element)
    {
        if (Availability.GetReason(element) is { Length: > 0 } reason)
        {
            return reason;
        }

        return LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>().Select(FindReason).FirstOrDefault(found => found is not null);
    }

    private static void Place(Grid grid, UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }
}
