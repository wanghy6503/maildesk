using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MailDesk.Gallery.Export;

/// <summary>
/// 兩種截圖方式，都只取得 Gallery 自己的畫面，絕不讀取螢幕像素：
/// 離屏繪製元素本身（內容比視窗高時輸出完整內容），以及請系統把 Gallery 視窗（含子視窗）畫進記憶體。
/// </summary>
internal static partial class Capture
{
    private const uint RenderFullContent = 0x00000002;
    private const int ExtendedFrameBounds = 9;

    /// <summary>以元素的完整版面尺寸離屏繪製，像素密度與它所在的螢幕相同。</summary>
    public static void SaveElement(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        DpiScale dpi = VisualTreeHelper.GetDpi(element);
        var bounds = new Rect(0, 0, element.ActualWidth, element.ActualHeight);
        var brush = new VisualBrush(element) { Stretch = Stretch.None, Viewbox = bounds, ViewboxUnits = BrushMappingMode.Absolute };
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawRectangle(brush, null, bounds);
        }

        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(bounds.Width * dpi.DpiScaleX),
            (int)Math.Ceiling(bounds.Height * dpi.DpiScaleY),
            dpi.PixelsPerInchX,
            dpi.PixelsPerInchY,
            PixelFormats.Pbgra32);
        bitmap.Render(visual);
        Save(bitmap, path);
    }

    /// <summary>
    /// 以 PrintWindow 加上完整內容旗標，請系統把視窗的畫面（包含網頁內容這類子視窗）畫進記憶體點陣圖。
    /// 不論視窗是否被其他程式遮住，結果都只有這個視窗；存檔時裁掉看不見的調整大小邊框。
    /// </summary>
    public static void SaveWindow(Window window, string path)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        if (!GetWindowRect(handle, out NativeRect rect))
        {
            throw new InvalidOperationException("The window rectangle could not be read.");
        }

        Marshal.ThrowExceptionForHR(DwmGetWindowAttribute(handle, ExtendedFrameBounds, out NativeRect frame, Marshal.SizeOf<NativeRect>()));
        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;

        nint screen = GetDC(0);
        nint memory = CreateCompatibleDC(screen);
        nint bitmap = CreateCompatibleBitmap(screen, width, height);
        nint previous = SelectObject(memory, bitmap);
        try
        {
            if (!PrintWindow(handle, memory, RenderFullContent))
            {
                throw new InvalidOperationException("The window could not be rendered for capture.");
            }

            BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var visible = new Int32Rect(frame.Left - rect.Left, frame.Top - rect.Top, frame.Right - frame.Left, frame.Bottom - frame.Top);
            Save(new CroppedBitmap(new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0), visible), path);
        }
        finally
        {
            SelectObject(memory, previous);
            DeleteObject(bitmap);
            DeleteDC(memory);
            _ = ReleaseDC(0, screen);
        }
    }

    private static void Save(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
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
    private static partial bool GetWindowRect(nint window, out NativeRect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PrintWindow(nint window, nint deviceContext, uint flags);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint window, int attribute, out NativeRect value, int size);

    // 只用來建立相容的記憶體繪圖面，不讀取螢幕上的任何像素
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
