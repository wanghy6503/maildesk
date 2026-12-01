using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MailDesk.UiProbe.Verification;

/// <summary>
/// 受測視窗自己的畫面。影像由系統的視窗合成器依這個視窗的內容繪出，
/// 不論視窗是否被其他程式遮住都只包含這個視窗，不會擷取到桌面上其他視窗的內容。
/// 座標一律是螢幕上的實體像素。
/// </summary>
internal sealed class ScreenShot
{
    private readonly byte[] _pixels;
    private readonly int _stride;
    private readonly Int32Rect _visible;

    private ScreenShot(BitmapSource image, int left, int top, Int32Rect visible)
    {
        Image = image;
        Left = left;
        Top = top;
        _visible = visible;
        _stride = image.PixelWidth * 4;
        _pixels = new byte[_stride * image.PixelHeight];
        image.CopyPixels(_pixels, _stride, 0);
    }

    public BitmapSource Image { get; }

    public int Left { get; }

    public int Top { get; }

    public static ScreenShot CaptureWindow(Window window)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        NativeMethods.GetWindowRect(handle, out NativeMethods.Rect rect);
        NativeMethods.Rect frame = VisibleFrame(handle);

        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;

        nint screen = NativeMethods.GetDC(0);
        nint memory = NativeMethods.CreateCompatibleDC(screen);
        nint bitmap = NativeMethods.CreateCompatibleBitmap(screen, width, height);
        nint previous = NativeMethods.SelectObject(memory, bitmap);
        try
        {
            if (!NativeMethods.PrintWindow(handle, memory, NativeMethods.RenderFullContent))
            {
                throw new InvalidOperationException("The window could not be rendered for capture.");
            }

            BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            FormatConvertedBitmap converted = new(source, PixelFormats.Bgra32, null, 0);
            converted.Freeze();

            // 視窗矩形包含看不見的調整大小邊框；存檔時只保留畫面上實際可見的範圍
            Int32Rect visible = new(frame.Left - rect.Left, frame.Top - rect.Top, frame.Right - frame.Left, frame.Bottom - frame.Top);
            return new ScreenShot(converted, rect.Left, rect.Top, visible);
        }
        finally
        {
            NativeMethods.SelectObject(memory, previous);
            NativeMethods.DeleteObject(bitmap);
            NativeMethods.DeleteDC(memory);
            _ = NativeMethods.ReleaseDC(0, screen);
        }
    }

    /// <summary>
    /// 螢幕上這個視窗的位置有多少比例的取樣點與視窗自己的畫面相同。接近 1 表示視窗完整顯示在螢幕上；
    /// 明顯偏低表示被其他視窗遮住。只比較像素、回傳比例，螢幕上的內容不會被保留或存檔。
    /// </summary>
    public double FractionVisibleOnScreen()
    {
        nint screen = NativeMethods.GetDC(0);
        nint memory = NativeMethods.CreateCompatibleDC(screen);
        nint bitmap = NativeMethods.CreateCompatibleBitmap(screen, _visible.Width, _visible.Height);
        nint previous = NativeMethods.SelectObject(memory, bitmap);
        try
        {
            NativeMethods.BitBlt(memory, 0, 0, _visible.Width, _visible.Height, screen, Left + _visible.X, Top + _visible.Y, NativeMethods.CopySource);
            BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            FormatConvertedBitmap converted = new(source, PixelFormats.Bgra32, null, 0);
            int stride = _visible.Width * 4;
            byte[] onScreen = new byte[stride * _visible.Height];
            converted.CopyPixels(onScreen, stride, 0);

            int same = 0;
            int total = 0;

            // 視窗邊緣有圓角與陰影的差異，取樣時避開
            for (int y = 24; y < _visible.Height - 24; y += 16)
            {
                for (int x = 24; x < _visible.Width - 24; x += 16)
                {
                    int screenOffset = (y * stride) + (x * 4);
                    int ownOffset = ((y + _visible.Y) * _stride) + ((x + _visible.X) * 4);
                    int difference = Math.Abs(onScreen[screenOffset] - _pixels[ownOffset])
                        + Math.Abs(onScreen[screenOffset + 1] - _pixels[ownOffset + 1])
                        + Math.Abs(onScreen[screenOffset + 2] - _pixels[ownOffset + 2]);
                    same += difference <= 24 ? 1 : 0;
                    total++;
                }
            }

            return total == 0 ? 0 : (double)same / total;
        }
        finally
        {
            NativeMethods.SelectObject(memory, previous);
            NativeMethods.DeleteObject(bitmap);
            NativeMethods.DeleteDC(memory);
            _ = NativeMethods.ReleaseDC(0, screen);
        }
    }

    public Color PixelAtScreen(int screenX, int screenY)
    {
        int offset = ((screenY - Top) * _stride) + ((screenX - Left) * 4);
        return Color.FromRgb(_pixels[offset + 2], _pixels[offset + 1], _pixels[offset]);
    }

    public static double Luminance(Color color) => (0.2126 * color.R) + (0.7152 * color.G) + (0.0722 * color.B);

    public void Save(string path) => SavePng(new CroppedBitmap(Image, _visible), path);

    /// <summary>把一塊區域以整數倍、不做平滑的方式放大後存檔，用來目視檢查文字邊緣是否銳利。</summary>
    public void SaveMagnified(string path, Int32Rect screenArea, int factor)
    {
        Int32Rect local = new(screenArea.X - Left, screenArea.Y - Top, screenArea.Width, screenArea.Height);
        CroppedBitmap crop = new(Image, local);

        DrawingVisual visual = new();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawImage(crop, new Rect(0, 0, local.Width * factor, local.Height * factor));
        }

        RenderTargetBitmap target = new(local.Width * factor, local.Height * factor, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        SavePng(target, path);
    }

    private static NativeMethods.Rect VisibleFrame(nint handle)
    {
        int result = NativeMethods.DwmGetWindowAttribute(
            handle,
            NativeMethods.ExtendedFrameBounds,
            out NativeMethods.Rect frame,
            Marshal.SizeOf<NativeMethods.Rect>());
        Marshal.ThrowExceptionForHR(result);
        return frame;
    }

    private static void SavePng(BitmapSource image, string path)
    {
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }
}
