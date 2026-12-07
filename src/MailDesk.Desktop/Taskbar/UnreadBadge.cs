using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using MailDesk.Presentation.Tray;

namespace MailDesk.Desktop.Taskbar;

/// <summary>
/// 工作列按鈕上的未讀徽章：以呈現模型的數字產生疊加圖示並附上說明文字，數字為零（或計數定義為不顯示）時移除疊加圖示。
/// </summary>
/// <remarks>
/// 疊加圖示畫在工作列按鈕上，不在應用程式的視窗裡，所以不隨主題變化：固定使用在淺色與深色工作列上都清楚的紅底白字。
/// 每次都依視窗目前的 DPI 重新繪製，換到不同縮放的螢幕時不會放大模糊。只能在介面執行緒上使用。
/// </remarks>
internal sealed class UnreadBadge : IDisposable
{
    // 疊加圖示在 100% 縮放下是 16×16
    private const double BaseSize = 16;

    private static readonly Color Background = Color.FromRgb(0xC4, 0x2B, 0x1C);
    private static readonly Color Foreground = Colors.White;

    private readonly Window _window;
    private readonly TrayViewModel _view;
    private double _renderedScale;
    private string? _renderedText;

    /// <param name="window">主視窗；它的工作列按鈕承載疊加圖示。</param>
    /// <param name="view">徽章的文字與說明文字的來源。</param>
    public UnreadBadge(Window window, TrayViewModel view)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(view);
        _window = window;
        _view = view;
        _window.TaskbarItemInfo ??= new TaskbarItemInfo();
        _view.PropertyChanged += OnViewChanged;
        _window.DpiChanged += OnDpiChanged;
        Update();
    }

    public void Dispose()
    {
        _view.PropertyChanged -= OnViewChanged;
        _window.DpiChanged -= OnDpiChanged;
    }

    private void OnViewChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TrayViewModel.BadgeText) or nameof(TrayViewModel.BadgeDescription))
        {
            Update();
        }
    }

    private void OnDpiChanged(object? sender, DpiChangedEventArgs e)
    {
        _renderedText = null;
        Update();
    }

    private void Update()
    {
        if (_window.TaskbarItemInfo is not { } info)
        {
            return;
        }

        if (_view.BadgeText is not { } text)
        {
            info.Overlay = null;
            info.Description = string.Empty;
            _renderedText = null;
            return;
        }

        double scale = VisualTreeHelper.GetDpi(_window).DpiScaleX;
        if (_renderedText != text || Math.Abs(_renderedScale - scale) > 0.001)
        {
            info.Overlay = Render(text, scale);
            _renderedText = text;
            _renderedScale = scale;
        }

        // 工作列以同一段文字作為疊加圖示的說明與按鈕的提示，所以數字移除時也要清掉它
        info.Description = _view.BadgeDescription ?? string.Empty;
    }

    /// <summary>以圓底與置中的數字繪製徽章；文字寬度超過圓形時依比例縮小，「99+」也能完整顯示。</summary>
    private static RenderTargetBitmap Render(string text, double scale)
    {
        int pixels = Math.Max(1, (int)Math.Round(BaseSize * scale));
        var background = new SolidColorBrush(Background);
        background.Freeze();
        var foreground = new SolidColorBrush(Foreground);
        foreground.Freeze();

        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var label = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            typeface,
            BaseSize * 0.62,
            foreground,
            scale);

        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            double radius = BaseSize / 2;
            context.DrawEllipse(background, null, new Point(radius, radius), radius, radius);

            double available = BaseSize * 0.86;
            double shrink = label.Width > available ? available / label.Width : 1;
            context.PushTransform(new TranslateTransform(
                radius - (label.Width * shrink / 2),
                radius - (label.Height * shrink / 2)));
            if (shrink < 1)
            {
                context.PushTransform(new ScaleTransform(shrink, shrink));
            }

            context.DrawText(label, new Point(0, 0));
            if (shrink < 1)
            {
                context.Pop();
            }

            context.Pop();
        }

        var bitmap = new RenderTargetBitmap(pixels, pixels, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
