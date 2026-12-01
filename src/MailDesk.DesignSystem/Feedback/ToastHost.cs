using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MailDesk.DesignSystem.Feedback;

/// <summary>
/// 把短暫通知（<see cref="ContentControl.Content"/>，通常是 <see cref="Toast"/>）以彈出層顯示在這個元件範圍的底部中央。
/// 外殼把它放在視窗根部、狀態列以上的整個區域，通知因此出現在狀態列上方的中央。
/// </summary>
/// <remarks>
/// <para>
/// 彈出層是獨立的頂層視窗，所以能蓋在網頁區上。它跟著擁有者視窗移動與調整大小，視窗最小化時隱藏、還原後再出現。
/// 系統預設把彈出層做成沒有擁有者、位於所有視窗最上層的視窗；這裡改成由所在的視窗擁有的一般層級視窗，
/// 它仍然永遠在擁有者視窗之上，但使用者切換到其他應用程式時不會蓋在那些應用程式上面。彈出層本身不會取得作用中狀態。
/// </para>
/// <para>
/// 滑鼠停在通知上或鍵盤焦點在其中時 <see cref="IsInteracting"/> 為 <see langword="true"/>，
/// 呼叫端據此暫停計時。外殼的區域循環以 <see cref="FocusContent"/> 把鍵盤焦點移進通知。
/// </para>
/// </remarks>
[TemplatePart(Name = PopupPart, Type = typeof(Popup))]
public class ToastHost : ContentControl
{
    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen), typeof(bool), typeof(ToastHost), new PropertyMetadata(false, (d, _) => ((ToastHost)d).UpdatePopup()));

    private static readonly DependencyPropertyKey IsInteractingKey = DependencyProperty.RegisterReadOnly(
        nameof(IsInteracting), typeof(bool), typeof(ToastHost), new PropertyMetadata(false, (d, _) => ((ToastHost)d).InteractionChanged?.Invoke(d, EventArgs.Empty)));

    public static readonly DependencyProperty IsInteractingProperty = IsInteractingKey.DependencyProperty;

    private const string PopupPart = "PART_Popup";
    private const int NoSize = 0x0001;
    private const int NoMove = 0x0002;
    private const int NoActivate = 0x0010;
    private const int OwnerIndex = -8;
    private static readonly nint NotTopmost = -2;

    private Popup? _popup;
    private Window? _window;
    private IInputElement? _returnFocus;
    private bool _closing;

    static ToastHost()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(ToastHost), new FrameworkPropertyMetadata(typeof(ToastHost)));
    }

    public ToastHost()
    {
        Loaded += (_, _) => Attach(Window.GetWindow(this));
        Unloaded += (_, _) => Attach(null);
    }

    /// <summary><see cref="IsInteracting"/> 改變時發生。</summary>
    public event EventHandler? InteractionChanged;

    /// <summary>是否顯示通知；關閉時依動態 token 淡出。</summary>
    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    /// <summary>滑鼠停在通知上，或鍵盤焦點在通知之中。</summary>
    public bool IsInteracting => (bool)GetValue(IsInteractingProperty);

    /// <summary>彈出層目前是否真的在畫面上；視窗最小化時為 <see langword="false"/>。</summary>
    public bool IsShowing => _popup?.IsOpen == true;

    /// <summary>
    /// 把鍵盤焦點移到通知中的第一個按鈕。通知關閉時焦點若仍在其中，回到呼叫這個方法之前擁有焦點的元素。
    /// </summary>
    /// <returns>通知正在顯示且焦點已移入時為 <see langword="true"/>。</returns>
    public bool FocusContent()
    {
        if (_popup is not { IsOpen: true, Child: { } child })
        {
            return false;
        }

        IInputElement? previous = Keyboard.FocusedElement;
        if (!child.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)))
        {
            return false;
        }

        if (previous is not null && !IsWithinToast(previous))
        {
            _returnFocus = previous;
        }

        return true;
    }

    public override void OnApplyTemplate()
    {
        if (_popup is not null)
        {
            _popup.Opened -= OnPopupOpened;
            _popup.Closed -= OnPopupClosed;
            Track(_popup.Child, false);
        }

        base.OnApplyTemplate();
        _popup = GetTemplateChild(PopupPart) as Popup;
        if (_popup is not null)
        {
            _popup.PlacementTarget = this;
            _popup.Placement = PlacementMode.Custom;
            _popup.CustomPopupPlacementCallback = Place;
            _popup.Opened += OnPopupOpened;
            _popup.Closed += OnPopupClosed;
            Track(_popup.Child, true);
        }

        UpdatePopup();
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, int flags);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", ExactSpelling = true)]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    private static double Seconds(object? resource) => resource is Duration { HasTimeSpan: true } duration ? duration.TimeSpan.TotalSeconds : 0;

    private void Attach(Window? window)
    {
        if (_window is not null)
        {
            _window.LocationChanged -= OnWindowMoved;
            _window.SizeChanged -= OnWindowMoved;
            _window.StateChanged -= OnWindowStateChanged;
        }

        _window = window;
        if (_window is not null)
        {
            _window.LocationChanged += OnWindowMoved;
            _window.SizeChanged += OnWindowMoved;
            _window.StateChanged += OnWindowStateChanged;
        }

        UpdatePopup();
    }

    private void UpdatePopup()
    {
        if (_popup is null)
        {
            return;
        }

        bool visible = IsOpen && _window is { WindowState: not WindowState.Minimized };
        if (visible)
        {
            _closing = false;
            if (!_popup.IsOpen)
            {
                _popup.IsOpen = true;
                Animate(0, 1, Seconds(TryFindResource("Md.Motion.Normal")), TryFindResource("Md.Motion.Ease.Enter") as IEasingFunction);
            }
            else
            {
                // 關閉動畫進行中又被要求顯示：直接回到完全不透明
                Animate(null, 1, 0, null);
            }
        }
        else if (_popup.IsOpen && !_closing)
        {
            // 最小化時立即隱藏；一般的關閉依動態 token 淡出後才真的關閉
            double seconds = IsOpen ? 0 : Seconds(TryFindResource("Md.Motion.Normal"));
            _closing = true;
            Animate(null, 0, seconds, TryFindResource("Md.Motion.Ease.Exit") as IEasingFunction, () =>
            {
                if (_closing)
                {
                    _closing = false;
                    ReturnFocus();
                    _popup.IsOpen = false;
                }
            });
        }
    }

    private void Animate(double? from, double to, double seconds, IEasingFunction? easing, Action? completed = null)
    {
        if (_popup?.Child is not UIElement child)
        {
            completed?.Invoke();
            return;
        }

        if (seconds <= 0)
        {
            child.BeginAnimation(OpacityProperty, null);
            child.Opacity = to;
            completed?.Invoke();
            return;
        }

        var animation = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromSeconds(seconds), EasingFunction = easing };
        if (completed is not null)
        {
            animation.Completed += (_, _) => completed();
        }

        child.BeginAnimation(OpacityProperty, animation);
    }

    private CustomPopupPlacement[] Place(Size popupSize, Size targetSize, Point offset)
    {
        // 這裡收到的尺寸可能是裝置像素；以內容的實際尺寸換算比例，讓間距維持設計的 DIP 值
        double scale = _popup?.Child is FrameworkElement { ActualWidth: > 0 } child ? popupSize.Width / child.ActualWidth : VisualTreeHelper.GetDpi(this).DpiScaleY;
        double gap = (TryFindResource("Md.Space.16") as double? ?? 0) * scale;
        return [new CustomPopupPlacement(new Point((targetSize.Width - popupSize.Width) / 2, targetSize.Height - popupSize.Height - gap), PopupPrimaryAxis.None)];
    }

    private void Reposition()
    {
        if (_popup is { IsOpen: true })
        {
            // 彈出層只在位移改變時重新計算位置；擁有者視窗移動或改變大小時以一次來回的位移觸發
            double offset = _popup.HorizontalOffset;
            _popup.HorizontalOffset = offset + 1;
            _popup.HorizontalOffset = offset;
        }
    }

    private void OnWindowMoved(object? sender, EventArgs e) => Reposition();

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdatePopup();

    private void OnPopupOpened(object? sender, EventArgs e)
    {
        // 系統的彈出層是沒有擁有者的最上層視窗。改為由這個視窗擁有、並取消最上層：
        // 被擁有的視窗永遠在擁有者之上、隨擁有者最小化，但不會蓋住使用者切換過去的其他應用程式
        if (_popup?.Child is { } child && PresentationSource.FromVisual(child) is HwndSource popup && PresentationSource.FromVisual(this) is HwndSource owner)
        {
            _ = SetWindowLongPtr(popup.Handle, OwnerIndex, owner.Handle);
            _ = SetWindowPos(popup.Handle, NotTopmost, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
        }

        Reposition();
    }

    private void OnPopupClosed(object? sender, EventArgs e) => UpdateInteraction();

    /// <summary>通知即將關閉而焦點仍在其中時，把焦點還給移入之前擁有它的元素；關閉之後焦點已經離開，無從判斷。</summary>
    private void ReturnFocus()
    {
        IInputElement? returnFocus = _returnFocus;
        _returnFocus = null;
        if (IsWithinToast(Keyboard.FocusedElement) && returnFocus is UIElement { IsVisible: true } element && PresentationSource.FromVisual(element) is not null)
        {
            element.Focus();
        }
    }

    private bool IsWithinToast(IInputElement? element) =>
        element is Visual node && _popup?.Child is { } child && (ReferenceEquals(node, child) || child.IsAncestorOf(node));

    private void Track(UIElement? child, bool track)
    {
        if (child is null)
        {
            return;
        }

        if (track)
        {
            child.MouseEnter += OnInteraction;
            child.MouseLeave += OnInteraction;
            child.IsKeyboardFocusWithinChanged += OnInteraction;
        }
        else
        {
            child.MouseEnter -= OnInteraction;
            child.MouseLeave -= OnInteraction;
            child.IsKeyboardFocusWithinChanged -= OnInteraction;
        }
    }

    private void OnInteraction(object sender, EventArgs e) => UpdateInteraction();

    private void OnInteraction(object sender, DependencyPropertyChangedEventArgs e) => UpdateInteraction();

    private void UpdateInteraction()
    {
        UIElement? child = _popup is { IsOpen: true } ? _popup.Child : null;
        SetValue(IsInteractingKey, child is not null && (child.IsMouseOver || child.IsKeyboardFocusWithin));
    }
}
