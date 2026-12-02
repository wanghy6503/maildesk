using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MailDesk.DesignSystem.Interaction;
using static MailDesk.Gallery.Pages.Foundations.PageParts;

namespace MailDesk.Gallery.Pages.Mail;

/// <summary>郵件元件頁面共用的版面零件：狀態表格的一列、並排的範例與強制顯示的互動狀態。</summary>
internal static class MailPageParts
{
    /// <summary>不做任何事的命令，讓需要命令才顯示的按鈕出現。</summary>
    public static ICommand NoOp { get; } = new NoOpCommand();

    /// <summary>狀態表格的一列：左側是狀態名稱，右側是元件。</summary>
    public static Grid Row(string label, UIElement content, double labelWidth = 160)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock caption = Text(label, "Caption", "Text.Secondary");
        caption.Margin = new Thickness(0, 4, 12, 0);
        row.Children.Add(caption);
        Grid.SetColumn(content as FrameworkElement ?? throw new ArgumentException("A row needs a framework element."), 1);
        row.Children.Add(content);
        return row;
    }

    /// <summary>並排的範例，每個範例上方有一行說明。</summary>
    public static WrapPanel Samples(params (string Label, UIElement Element)[] samples)
    {
        var panel = new WrapPanel();
        foreach ((string label, UIElement element) in samples)
        {
            var cell = new StackPanel { Margin = new Thickness(0, 0, 24, 16) };
            TextBlock caption = Text(label, "Caption", "Text.Secondary");
            caption.Margin = new Thickness(0, 0, 0, 4);
            cell.Children.Add(caption);
            cell.Children.Add(element);
            panel.Children.Add(cell);
        }

        return panel;
    }

    /// <summary>以 InteractionState 強制顯示滑過、按下或鍵盤焦點，靜態截圖才看得到這些狀態。</summary>
    public static T Preview<T>(T element, InteractionPreview preview)
        where T : DependencyObject
    {
        InteractionState.SetPreview(element, preview);
        return element;
    }

    /// <summary>固定寬度的內容表面，外框是窗格的邊線；郵件列與清單放在裡面才是實際的樣子。</summary>
    public static Border Pane(UIElement child, double width)
    {
        var pane = new Border { Width = width, BorderThickness = new Thickness(1), Child = child, HorizontalAlignment = HorizontalAlignment.Left };
        pane.SetResourceReference(Border.BackgroundProperty, "Md.Brush.Surface.Content");
        pane.SetResourceReference(Border.BorderBrushProperty, "Md.Brush.Border.Default");
        return pane;
    }

    private sealed class NoOpCommand : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter)
        {
        }
    }
}
