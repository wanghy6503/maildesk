using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MailDesk.Desktop.Tray;

/// <summary>
/// 系統匣圖示的產生：以向量繪製一個信封，依每個尺寸重新繪製後組成一個多尺寸的圖示，高 DPI 下不會模糊。
/// 一般狀態是線條的信封，有未讀時信封填滿並加上一個圓點，兩種狀態在 16 像素下也分得出來。
/// </summary>
/// <remarks>
/// 顏色是單色的：工作列是淺色時用深色的圖示，深色時用淺色的圖示，與系統匣其他圖示一致。
/// 只能在介面執行緒上呼叫（使用 WPF 的繪製）。
/// </remarks>
internal static class TrayIcons
{
    /// <summary>
    /// 圖示中包含的像素尺寸。涵蓋 100%、125%、150% 與 200% 的縮放，Windows 依目前的 DPI 挑選最接近的一個。
    /// </summary>
    private static readonly int[] Sizes = [16, 20, 24, 32];

    private static readonly Color DarkForeground = Color.FromRgb(0x1A, 0x1A, 0x1A);
    private static readonly Color LightForeground = Color.FromRgb(0xF2, 0xF2, 0xF2);

    /// <summary>工作列目前是不是淺色（圖示因此要用深色）。讀不到時當作深色的工作列。</summary>
    public static bool IsTaskbarLight()
    {
        using RegistryKey? personalize = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return personalize?.GetValue("SystemUsesLightTheme") is int light && light != 0;
    }

    /// <summary>
    /// 產生系統匣圖示。呼叫端在狀態或工作列的淺深色改變時重新產生，並處置上一個圖示。
    /// </summary>
    /// <param name="hasUnread">有未讀郵件：信封填滿並加上圓點。</param>
    /// <param name="taskbarIsLight">工作列是淺色：使用深色的圖示。</param>
    public static System.Drawing.Icon Create(bool hasUnread, bool taskbarIsLight)
    {
        Color foreground = taskbarIsLight ? DarkForeground : LightForeground;
        var frames = new List<byte[]>(Sizes.Length);
        foreach (int size in Sizes)
        {
            frames.Add(EncodePng(Render(size, foreground, hasUnread)));
        }

        using var stream = new MemoryStream();
        WriteIcon(stream, frames);
        stream.Position = 0;
        return new System.Drawing.Icon(stream);
    }

    /// <summary>以目前的尺寸為單位繪製信封：外框、封口，有未讀時填滿並在右上角加一個圓點。</summary>
    private static RenderTargetBitmap Render(int size, Color foreground, bool hasUnread)
    {
        double thickness = Math.Max(1, Math.Round(size / 16.0));
        var brush = new SolidColorBrush(foreground);
        brush.Freeze();
        var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();

        // 半個線寬的內縮讓外框落在像素的中線上，線條因此不會被平均到兩個像素而顯得模糊
        double inset = (thickness / 2) + Math.Round(size * 0.09);
        double top = Math.Round(size * 0.24) + (thickness / 2);
        double bottom = size - inset - Math.Round(size * 0.04);
        var body = new Rect(inset, top, size - (inset * 2), bottom - top);
        double corner = Math.Max(1, size * 0.1);

        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawRoundedRectangle(hasUnread ? brush : null, pen, body, corner, corner);

            // 封口：從左上角與右上角斜到中央偏下，有未讀時信封已經填滿，封口改以背景色挖空才看得見
            var flap = new StreamGeometry();
            using (StreamGeometryContext line = flap.Open())
            {
                line.BeginFigure(new Point(body.Left + (thickness / 2), body.Top + (body.Height * 0.12)), isFilled: false, isClosed: false);
                line.LineTo(new Point(body.Left + (body.Width / 2), body.Top + (body.Height * 0.62)), isStroked: true, isSmoothJoin: true);
                line.LineTo(new Point(body.Right - (thickness / 2), body.Top + (body.Height * 0.12)), isStroked: true, isSmoothJoin: true);
            }

            flap.Freeze();
            context.DrawGeometry(null, hasUnread ? Cutout(pen) : pen, flap);

            if (hasUnread)
            {
                // 右上角的圓點：先以背景色留出一圈間隙，再畫實心的點，疊在信封上也看得清楚
                var centre = new Point(size - inset - (size * 0.08), top + (size * 0.06));
                double radius = size * 0.16;
                context.DrawEllipse(null, Cutout(new Pen(brush, thickness * 1.6)), centre, radius, radius);
                context.DrawEllipse(brush, null, centre, radius, radius);
            }
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>把線條改成挖空：畫在已經填滿的信封上時看起來像是鏤空的線。</summary>
    private static Pen Cutout(Pen pen)
    {
        var cutout = pen.Clone();
        cutout.Brush = Brushes.Transparent;
        cutout.Freeze();
        return cutout;
    }

    private static byte[] EncodePng(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>
    /// 把各尺寸的 PNG 組成一個圖示檔：標頭、每個尺寸一筆目錄，接著是影像資料。
    /// Windows Vista 之後的圖示可以直接內嵌 PNG，不需要另外產生點陣與遮罩。
    /// </summary>
    private static void WriteIcon(Stream stream, List<byte[]> frames)
    {
        const int HeaderLength = 6;
        const int EntryLength = 16;
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)frames.Count);

        int offset = HeaderLength + (EntryLength * frames.Count);
        for (int index = 0; index < frames.Count; index++)
        {
            int size = Sizes[index];
            writer.Write((byte)(size >= 256 ? 0 : size));
            writer.Write((byte)(size >= 256 ? 0 : size));
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(frames[index].Length);
            writer.Write(offset);
            offset += frames[index].Length;
        }

        foreach (byte[] frame in frames)
        {
            writer.Write(frame);
        }

        writer.Flush();
    }
}
