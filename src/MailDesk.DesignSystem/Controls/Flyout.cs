using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 附著在觸發控制項旁的浮動表面。開啟時焦點移進內容的第一個可取得焦點的元素；
/// 點擊外部或按 Esc 關閉，關閉後焦點回到 <see cref="PlacementTarget"/>。
/// </summary>
/// <remarks>
/// 飛出視窗本身不佔版面，放在觸發控制項附近的任何位置即可。觸發控制項通常是一個按鈕，按下時把 <see cref="IsOpen"/> 設為 <see langword="true"/>；
/// 開啟中再點一次觸發控制項會關閉飛出視窗，而不是關閉後立刻又被同一次點擊打開。
/// </remarks>
[TemplatePart(Name = PopupPart, Type = typeof(Popup))]
public class Flyout : ContentControl
{
    private const string PopupPart = "PART_Popup";

    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen),
        typeof(bool),
        typeof(Flyout),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, null, CoerceIsOpen));

    public static readonly DependencyProperty PlacementTargetProperty = DependencyProperty.Register(
        nameof(PlacementTarget), typeof(UIElement), typeof(Flyout), new PropertyMetadata(null));

    public static readonly DependencyProperty PlacementProperty = DependencyProperty.Register(
        nameof(Placement), typeof(PlacementMode), typeof(Flyout), new PropertyMetadata(PlacementMode.Bottom));

    private Popup? _popup;
    private bool _closedByTargetPress;

    static Flyout()
    {
        FocusableProperty.OverrideMetadata(typeof(Flyout), new FrameworkPropertyMetadata(false));
    }

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    /// <summary>飛出視窗附著的控制項，也是關閉後取回焦點的控制項。</summary>
    public UIElement? PlacementTarget
    {
        get => (UIElement?)GetValue(PlacementTargetProperty);
        set => SetValue(PlacementTargetProperty, value);
    }

    public PlacementMode Placement
    {
        get => (PlacementMode)GetValue(PlacementProperty);
        set => SetValue(PlacementProperty, value);
    }

    public override void OnApplyTemplate()
    {
        if (_popup is not null)
        {
            _popup.Opened -= OnOpened;
            _popup.Closed -= OnClosed;
        }

        base.OnApplyTemplate();
        _popup = GetTemplateChild(PopupPart) as Popup;
        if (_popup is not null)
        {
            _popup.Opened += OnOpened;
            _popup.Closed += OnClosed;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // 內容在彈出視窗中，但按鍵事件會沿著邏輯父項傳到這裡
        if (e.Key == Key.Escape && IsOpen)
        {
            SetCurrentValue(IsOpenProperty, false);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private static object CoerceIsOpen(DependencyObject d, object value) =>
        (bool)value && ((Flyout)d)._closedByTargetPress ? false : value;

    private void OnOpened(object? sender, EventArgs e)
    {
        if (_popup?.Child is UIElement child)
        {
            child.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        UIElement? target = PlacementTarget;
        if (target is null)
        {
            return;
        }

        // 點擊觸發控制項造成的關閉：同一次點擊放開時觸發控制項會要求再次開啟，忽略那一次
        if (target.IsMouseOver && Mouse.LeftButton == MouseButtonState.Pressed)
        {
            _closedByTargetPress = true;
            target.PreviewMouseLeftButtonUp += OnTargetReleased;
        }

        target.Focus();
    }

    private void OnTargetReleased(object sender, MouseButtonEventArgs e)
    {
        ((UIElement)sender).PreviewMouseLeftButtonUp -= OnTargetReleased;

        // 觸發控制項的點擊在放開事件的處理過程中發生，之後才恢復正常的開啟
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => _closedByTargetPress = false);
    }
}
