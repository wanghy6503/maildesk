using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 窗格之間的分隔線：拖曳或以鍵盤調整相鄰窗格的寬（垂直的分隔線）或高（水平的分隔線）。
/// <see cref="RangeBase.Value"/> 就是被調整的窗格目前的尺寸；最小值、最大值與 <see cref="DefaultValue"/> 由使用它的畫面提供，
/// 畫面把窗格的寬或高與 <see cref="RangeBase.Value"/> 雙向繫結。
/// </summary>
/// <remarks>
/// 鍵盤：方向鍵每次移動 <see cref="RangeBase.SmallChange"/>（樣式設為設計系統的鍵盤步距），Home 與 End 到最小與最大值，
/// Enter 恢復預設值；滑鼠雙擊也恢復預設值。方向鍵移動的是分隔線本身的位置：
/// 被調整的窗格在分隔線的右側或下方時設定 <see cref="IsPaneAfter"/>，向右或向下移動會讓它變小。
/// 輔助技術看到的是一個可調整的值，能讀出目前的尺寸與範圍，也能直接設定。
/// </remarks>
[TemplatePart(Name = ThumbPart, Type = typeof(Thumb))]
public class PaneSplitter : RangeBase
{
    private const string ThumbPart = "PART_Thumb";

    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(
        nameof(Orientation), typeof(Orientation), typeof(PaneSplitter), new PropertyMetadata(Orientation.Vertical));

    public static readonly DependencyProperty DefaultValueProperty = DependencyProperty.Register(
        nameof(DefaultValue), typeof(double), typeof(PaneSplitter), new PropertyMetadata(0.0));

    public static readonly DependencyProperty IsPaneAfterProperty = DependencyProperty.Register(
        nameof(IsPaneAfter), typeof(bool), typeof(PaneSplitter), new PropertyMetadata(false));

    private Thumb? _thumb;

    static PaneSplitter()
    {
        FocusableProperty.OverrideMetadata(typeof(PaneSplitter), new FrameworkPropertyMetadata(true));
    }

    /// <summary>分隔線本身的方向：<see cref="Orientation.Vertical"/> 是左右相鄰的窗格之間的直線，調整寬度。</summary>
    public Orientation Orientation
    {
        get => (Orientation)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    /// <summary>Enter 或雙擊時恢復的尺寸。</summary>
    public double DefaultValue
    {
        get => (double)GetValue(DefaultValueProperty);
        set => SetValue(DefaultValueProperty, value);
    }

    /// <summary>被調整的窗格位於分隔線的右側（或下方）。</summary>
    public bool IsPaneAfter
    {
        get => (bool)GetValue(IsPaneAfterProperty);
        set => SetValue(IsPaneAfterProperty, value);
    }

    public override void OnApplyTemplate()
    {
        if (_thumb is not null)
        {
            _thumb.DragDelta -= OnDragDelta;
            _thumb.MouseDoubleClick -= OnDoubleClick;
        }

        base.OnApplyTemplate();
        _thumb = GetTemplateChild(ThumbPart) as Thumb;
        if (_thumb is not null)
        {
            _thumb.DragDelta += OnDragDelta;
            _thumb.MouseDoubleClick += OnDoubleClick;
        }
    }

    /// <summary>恢復預設值。</summary>
    public void Reset() => SetCurrentValue(ValueProperty, DefaultValue);

    protected override AutomationPeer OnCreateAutomationPeer() => new PaneSplitterAutomationPeer(this);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        bool vertical = Orientation == Orientation.Vertical;
        double? target = e.Key switch
        {
            Key.Left when vertical => Value - Step,
            Key.Right when vertical => Value + Step,
            Key.Up when !vertical => Value - Step,
            Key.Down when !vertical => Value + Step,
            Key.Home => Minimum,
            Key.End => Maximum,
            Key.Enter => DefaultValue,
            _ => null,
        };

        if (target is { } value)
        {
            SetCurrentValue(ValueProperty, value);
            e.Handled = true;
        }
        else
        {
            base.OnKeyDown(e);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        // 拖曳時取得焦點，之後可以直接改用鍵盤微調
        Focus();
        base.OnMouseLeftButtonDown(e);
    }

    // 方向鍵與拖曳都是移動分隔線本身；窗格在分隔線之後時，分隔線往後移會讓窗格變小
    private double Step => IsPaneAfter ? -SmallChange : SmallChange;

    private void OnDragDelta(object sender, DragDeltaEventArgs e)
    {
        double delta = Orientation == Orientation.Vertical ? e.HorizontalChange : e.VerticalChange;
        SetCurrentValue(ValueProperty, Value + (IsPaneAfter ? -delta : delta));
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        Reset();
        e.Handled = true;
    }

    private sealed class PaneSplitterAutomationPeer(PaneSplitter owner) : RangeBaseAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Thumb;

        protected override string GetClassNameCore() => nameof(PaneSplitter);

        protected override bool IsContentElementCore() => true;
    }
}
