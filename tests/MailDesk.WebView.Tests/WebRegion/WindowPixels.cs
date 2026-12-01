using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MailDesk.WebView.Tests.WebRegion;

/// <summary>
/// 測試視窗用戶端區域的畫面，由系統把視窗（包含網頁內容這類子視窗）畫進記憶體取得。
/// 不論視窗是否被其他程式遮住都只有這個視窗自己的內容，絕不讀取螢幕像素。
/// </summary>
internal sealed partial class WindowPixels
{
    private const uint ClientOnly = 0x00000001;
    private const uint RenderFullContent = 0x00000002;

    private readonly Window _window;
    private readonly byte[] _pixels;
    private readonly int _stride;
    private readonly double _scale;

    private WindowPixels(Window window, BitmapSource image)
    {
        _window = window;
        Image = image;
        _scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        _stride = image.PixelWidth * 4;
        _pixels = new byte[_stride * image.PixelHeight];
        image.CopyPixels(_pixels, _stride, 0);
    }

    public BitmapSource Image { get; }

    public static WindowPixels Capture(Window window)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        if (!GetClientRect(handle, out NativeRect client))
        {
            throw new InvalidOperationException("The client rectangle could not be read.");
        }

        // 只用來建立相容的記憶體繪圖面，不讀取螢幕上的任何像素
        nint screen = GetDC(0);
        nint memory = CreateCompatibleDC(screen);
        nint bitmap = CreateCompatibleBitmap(screen, client.Right, client.Bottom);
        nint previous = SelectObject(memory, bitmap);
        try
        {
            if (!PrintWindow(handle, memory, ClientOnly | RenderFullContent))
            {
                throw new InvalidOperationException("The window could not be rendered for capture.");
            }

            BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            converted.Freeze();
            return new WindowPixels(window, converted);
        }
        finally
        {
            SelectObject(memory, previous);
            DeleteObject(bitmap);
            DeleteDC(memory);
            _ = ReleaseDC(0, screen);
        }
    }

    /// <summary>元素內某一點（DIP）所在的像素。</summary>
    public Color At(UIElement element, double x, double y)
    {
        (int px, int py) = ToPixel(element, x, y);
        int offset = (py * _stride) + (px * 4);
        return Color.FromRgb(_pixels[offset + 2], _pixels[offset + 1], _pixels[offset]);
    }

    /// <summary>元素在擷取影像中的範圍（實體像素）。</summary>
    public Int32Rect Bounds(FrameworkElement element)
    {
        (int left, int top) = ToPixel(element, 0, 0);
        (int right, int bottom) = ToPixel(element, element.ActualWidth, element.ActualHeight);
        return new Int32Rect(left, top, right - left, bottom - top);
    }

    public bool SameAs(WindowPixels other) => _pixels.AsSpan().SequenceEqual(other._pixels);

    public Color AtPixel(int x, int y)
    {
        int offset = (y * _stride) + (x * 4);
        return Color.FromRgb(_pixels[offset + 2], _pixels[offset + 1], _pixels[offset]);
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Image));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }

    private (int X, int Y) ToPixel(UIElement element, double x, double y)
    {
        Point point = element.TransformToAncestor(_window).Transform(new Point(x, y));
        return ((int)Math.Round(point.X * _scale), (int)Math.Round(point.Y * _scale));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint window, out NativeRect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PrintWindow(nint window, nint deviceContext, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint window);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint window, nint deviceContext);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint deviceContext);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleBitmap(nint deviceContext, int width, int height);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint deviceContext, nint value);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint value);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint deviceContext);
}
