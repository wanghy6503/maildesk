using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MailDesk.Presentation.Calendar;

namespace MailDesk.Desktop.Calendar;

/// <summary>
/// 檢視中的一個事件：資料內容是 <see cref="CalendarEventItemViewModel"/>，按下時以它為參數執行命令。
/// </summary>
/// <remarks>
/// 事件的元素在切換期間會被沿用來顯示另一個事件；每個繫結在資料內容改變時都要重新解析與訂閱，事件很多時這是切換期間主要的成本。
/// 所以這個元素不用繫結，而是在資料內容改變與事件的屬性改變時，直接把值設到範本中具名的元素上（標題 <c>Title</c>、時間 <c>Time</c>、
/// 標示 <c>Marks</c>、一行的寫法 <c>Line</c>、外框 <c>Chip</c> 與色條 <c>Bar</c>；範本只需要其中用到的），值沒有改變的不設定。
/// 自動化名稱與工具提示是事件的名稱（標題、時間、行事曆與標示）。
/// </remarks>
internal sealed class CalendarEventChip : Button
{
    /// <summary>內容的底色（以動態資源設定）：事件的底色與色條依它調整對比，主題切換時跟著重新計算。</summary>
    public static readonly DependencyProperty SurfaceBrushProperty = DependencyProperty.Register(
        nameof(SurfaceBrush), typeof(Brush), typeof(CalendarEventChip), new PropertyMetadata(null, (owner, _) => ((CalendarEventChip)owner).Refresh()));

    /// <summary>事件是選取的事件；範本以它顯示選取的外框。</summary>
    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
        nameof(IsSelected), typeof(bool), typeof(CalendarEventChip), new PropertyMetadata(false));

    private CalendarEventItemViewModel? _item;
    private Border? _chip;
    private Border? _bar;
    private FrameworkElement? _title;
    private FrameworkElement? _time;
    private FrameworkElement? _marks;
    private FrameworkElement? _line;

    public CalendarEventChip() => DataContextChanged += OnDataContextChanged;

    public Brush? SurfaceBrush
    {
        get => (Brush?)GetValue(SurfaceBrushProperty);
        set => SetValue(SurfaceBrushProperty, value);
    }

    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _chip = GetTemplateChild("Chip") as Border;
        _bar = GetTemplateChild("Bar") as Border;
        _title = GetTemplateChild("Title") as FrameworkElement;
        _time = GetTemplateChild("Time") as FrameworkElement;
        _marks = GetTemplateChild("Marks") as FrameworkElement;
        _line = GetTemplateChild("Line") as FrameworkElement;
        Refresh();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_item is not null)
        {
            _item.PropertyChanged -= OnItemChanged;
        }

        _item = e.NewValue as CalendarEventItemViewModel;
        if (_item is not null)
        {
            _item.PropertyChanged += OnItemChanged;
        }

        Refresh();
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    /// <summary>把事件的值設到元素上；沒有事件時（備用的元素、議程中日期的列）保留原樣，它們不顯示。</summary>
    private void Refresh()
    {
        if (_item is not { } item)
        {
            return;
        }

        if (!ReferenceEquals(CommandParameter, item))
        {
            CommandParameter = item;
        }

        if (!string.Equals(AutomationProperties.GetName(this), item.AutomationName, StringComparison.Ordinal))
        {
            AutomationProperties.SetName(this, item.AutomationName);
            ToolTip = item.AutomationName;
        }

        if (IsSelected != item.IsSelected)
        {
            IsSelected = item.IsSelected;
        }

        TextDecorationCollection? decorations = item.IsCancelled ? TextDecorations.Strikethrough : null;
        SetText(_title, item.Title, decorations);
        SetText(_time, item.TimeText, null);
        SetText(_line, item.LineText, decorations);
        if (_marks is not null)
        {
            SetText(_marks, item.MarksText ?? string.Empty, null);
            Visibility marks = item.MarksText is null ? Visibility.Collapsed : Visibility.Visible;
            if (_marks.Visibility != marks)
            {
                _marks.Visibility = marks;
            }
        }

        // 筆刷以顏色、底色與用途快取，同一個行事曆的事件拿到的是同一個物件
        if (_chip is not null)
        {
            Brush fill = CalendarBrushes.For(item.Color, SurfaceBrush, fill: true);
            if (!ReferenceEquals(_chip.Background, fill))
            {
                _chip.Background = fill;
            }
        }

        if (_bar is not null)
        {
            Brush bar = CalendarBrushes.For(item.Color, SurfaceBrush, fill: false);
            if (!ReferenceEquals(_bar.Background, bar))
            {
                _bar.Background = bar;
            }
        }
    }

    /// <summary>設定一行文字（範本中的文字區塊或 <see cref="CalendarTextLine"/>）。</summary>
    private static void SetText(FrameworkElement? part, string text, TextDecorationCollection? decorations)
    {
        switch (part)
        {
            case CalendarTextLine line:
                if (!string.Equals(line.Text, text, StringComparison.Ordinal))
                {
                    line.Text = text;
                }

                if (!ReferenceEquals(line.TextDecorations, decorations))
                {
                    line.TextDecorations = decorations;
                }

                break;
            case TextBlock block:
                if (!string.Equals(block.Text, text, StringComparison.Ordinal))
                {
                    block.Text = text;
                }

                if (!ReferenceEquals(block.TextDecorations, decorations))
                {
                    block.TextDecorations = decorations;
                }

                break;
        }
    }
}
