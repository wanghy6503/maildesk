using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace MailDesk.DesignSystem.Interaction;

/// <summary>要強制顯示的互動狀態；可以同時指定多個。</summary>
[Flags]
public enum InteractionPreview
{
    None = 0,
    Hover = 1,
    Pressed = 2,
    Focus = 4,
}

/// <summary>
/// 元件的滑過、按下與鍵盤焦點狀態。樣式以這裡的 <c>IsHovered</c>、<c>IsPressed</c>、<c>IsFocusVisible</c> 作為觸發條件，
/// 而不是直接使用 <c>IsMouseOver</c> 這類只能由真實輸入改變的屬性。
/// </summary>
/// <remarks>
/// 這樣做有兩個目的：靜態的截圖可以用 <see cref="PreviewProperty"/> 強制呈現任何一種狀態；
/// 鍵盤焦點框只在焦點是由鍵盤移過來時顯示，所有元件的判斷方式一致。
/// 樣式在自己套用的元素上把 <see cref="TrackProperty"/> 設為 <see langword="true"/> 即可開始追蹤。
/// </remarks>
public static class InteractionState
{
    public static readonly DependencyProperty TrackProperty = DependencyProperty.RegisterAttached(
        "Track", typeof(bool), typeof(InteractionState), new PropertyMetadata(false, OnTrackChanged));

    /// <summary>向下繼承：設在一個容器上，容器內所有追蹤中的元件都呈現指定的狀態。</summary>
    public static readonly DependencyProperty PreviewProperty = DependencyProperty.RegisterAttached(
        "Preview",
        typeof(InteractionPreview),
        typeof(InteractionState),
        new FrameworkPropertyMetadata(InteractionPreview.None, FrameworkPropertyMetadataOptions.Inherits, OnInputChanged));

    private static readonly DependencyPropertyKey IsHoveredKey = DependencyProperty.RegisterAttachedReadOnly(
        "IsHovered", typeof(bool), typeof(InteractionState), new PropertyMetadata(false));

    private static readonly DependencyPropertyKey IsPressedKey = DependencyProperty.RegisterAttachedReadOnly(
        "IsPressed", typeof(bool), typeof(InteractionState), new PropertyMetadata(false));

    private static readonly DependencyPropertyKey IsFocusVisibleKey = DependencyProperty.RegisterAttachedReadOnly(
        "IsFocusVisible", typeof(bool), typeof(InteractionState), new PropertyMetadata(false));

    public static readonly DependencyProperty IsHoveredProperty = IsHoveredKey.DependencyProperty;

    public static readonly DependencyProperty IsPressedProperty = IsPressedKey.DependencyProperty;

    public static readonly DependencyProperty IsFocusVisibleProperty = IsFocusVisibleKey.DependencyProperty;

    // 真實輸入造成的按下與鍵盤焦點。與強制顯示的狀態分開保存，兩者任一成立就呈現該狀態
    private static readonly DependencyProperty PressedByInputProperty = DependencyProperty.RegisterAttached(
        "PressedByInput", typeof(bool), typeof(InteractionState), new PropertyMetadata(false, OnInputChanged));

    private static readonly DependencyProperty FocusedByKeyboardProperty = DependencyProperty.RegisterAttached(
        "FocusedByKeyboard", typeof(bool), typeof(InteractionState), new PropertyMetadata(false, OnInputChanged));

    public static bool GetTrack(DependencyObject element) => (bool)element.GetValue(TrackProperty);

    public static void SetTrack(DependencyObject element, bool value) => element.SetValue(TrackProperty, value);

    public static InteractionPreview GetPreview(DependencyObject element) => (InteractionPreview)element.GetValue(PreviewProperty);

    public static void SetPreview(DependencyObject element, InteractionPreview value) => element.SetValue(PreviewProperty, value);

    public static bool GetIsHovered(DependencyObject element) => (bool)element.GetValue(IsHoveredProperty);

    public static bool GetIsPressed(DependencyObject element) => (bool)element.GetValue(IsPressedProperty);

    public static bool GetIsFocusVisible(DependencyObject element) => (bool)element.GetValue(IsFocusVisibleProperty);

    private static void OnTrackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        // 事件處理常式都是靜態方法，元素不會因為被追蹤而無法回收
        if ((bool)e.NewValue)
        {
            element.MouseEnter += OnMouseOverChanged;
            element.MouseLeave += OnMouseOverChanged;
            element.GotKeyboardFocus += OnKeyboardFocusChanged;
            element.LostKeyboardFocus += OnKeyboardFocusChanged;

            if (element is ButtonBase)
            {
                // 按鈕的按下狀態也會由空白鍵觸發，只有它自己的屬性知道
                BindingOperations.SetBinding(
                    element,
                    PressedByInputProperty,
                    new Binding { Path = new PropertyPath(ButtonBase.IsPressedProperty), RelativeSource = RelativeSource.Self, Mode = BindingMode.OneWay });
            }
            else
            {
                element.PreviewMouseLeftButtonDown += OnMouseDown;
                element.PreviewMouseLeftButtonUp += OnMouseReleased;
                element.MouseLeave += OnMouseReleased;
            }
        }
        else
        {
            element.MouseEnter -= OnMouseOverChanged;
            element.MouseLeave -= OnMouseOverChanged;
            element.GotKeyboardFocus -= OnKeyboardFocusChanged;
            element.LostKeyboardFocus -= OnKeyboardFocusChanged;
            element.PreviewMouseLeftButtonDown -= OnMouseDown;
            element.PreviewMouseLeftButtonUp -= OnMouseReleased;
            element.MouseLeave -= OnMouseReleased;
            BindingOperations.ClearBinding(element, PressedByInputProperty);
            element.ClearValue(PressedByInputProperty);
            element.ClearValue(FocusedByKeyboardProperty);
        }

        Update(element);
    }

    private static void OnMouseOverChanged(object sender, MouseEventArgs e) => Update((UIElement)sender);

    private static void OnMouseDown(object sender, MouseButtonEventArgs e) => ((UIElement)sender).SetValue(PressedByInputProperty, true);

    private static void OnMouseReleased(object sender, MouseEventArgs e) => ((UIElement)sender).SetValue(PressedByInputProperty, false);

    private static void OnKeyboardFocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        UIElement element = (UIElement)sender;

        // 焦點由滑鼠點擊取得時不顯示焦點框；由鍵盤移過來時才顯示
        bool byKeyboard = element.IsKeyboardFocused && InputManager.Current.MostRecentInputDevice is KeyboardDevice;
        element.SetValue(FocusedByKeyboardProperty, byKeyboard);
    }

    private static void OnInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is UIElement element && GetTrack(element))
        {
            Update(element);
        }
    }

    private static void Update(UIElement element)
    {
        bool tracking = GetTrack(element);
        InteractionPreview preview = tracking ? GetPreview(element) : InteractionPreview.None;

        element.SetValue(IsHoveredKey, tracking && (element.IsMouseOver || preview.HasFlag(InteractionPreview.Hover)));
        element.SetValue(IsPressedKey, tracking && ((bool)element.GetValue(PressedByInputProperty) || preview.HasFlag(InteractionPreview.Pressed)));
        element.SetValue(IsFocusVisibleKey, tracking && ((bool)element.GetValue(FocusedByKeyboardProperty) || preview.HasFlag(InteractionPreview.Focus)));
    }
}
