using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;

namespace MailDesk.E2E.Tests.Harness;

/// <summary>
/// 把視窗或視窗中的一塊區域存成 PNG。
/// </summary>
/// <remarks>
/// 擷取方式的取捨：
/// <list type="bullet">
/// <item>
/// 從螢幕複製像素最忠實（含圓角、DWM 繪製的邊框與作用中標題列），但視窗必須在最上層且未被遮住。
/// 測試執行時桌面可能正被人使用，系統的前景鎖定常讓 SetForegroundWindow 失敗，就算設成最上層也可能被其他最上層視窗蓋住；
/// 實測同一支程式連續兩次執行，一次拿到正確畫面，另一次拍到的是蓋在上面的另一個應用程式。
/// 即使成功，圓角外側仍會混入桌面像素。
/// </item>
/// <item>
/// 請視窗透過 DWM 自行繪製（PrintWindow 加上完整內容旗標）不受遮擋與焦點影響，實測在被遮住時仍得到完整的標題列與內容，
/// 一個視窗約 50 到 70 毫秒。代價是圓角呈現為直角；DWM 在左、右、下緣畫的細框（175% 時約 2 像素灰色）會成為黑色，
/// 與一次成功的螢幕擷取比對，其餘差異只在標題列的作用中狀態，內容區域相同。標題列依視窗當時是否為作用中而呈現；
/// 系統背景材質（Mica 等）在非作用中時本來就是純色，作用中時則可能與螢幕上看到的有差異。
/// </item>
/// </list>
/// 截圖要能在有人使用的桌面上穩定重現，因此採用第二種方式。
/// 視窗矩形包含看不見的縮放邊框，一律裁切到 DWM 回報的實際可見範圍，畫面外緣不會有透明或桌面像素。
/// </remarks>
internal static class ScreenCapture
{
    /// <summary>視窗在螢幕上實際可見的範圍，以實體像素表示，不含看不見的縮放邊框。</summary>
    public static Rectangle GetVisibleBounds(nint windowHandle)
    {
        DpiAwareness.Ensure();
        int result = NativeMethods.DwmGetWindowAttribute(
            windowHandle,
            NativeMethods.DwmwaExtendedFrameBounds,
            out NativeMethods.Rect frame,
            System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.Rect>());
        if (result != 0)
        {
            throw new Win32Exception(result, $"Could not read the visible bounds of window 0x{windowHandle:X}.");
        }

        return Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom);
    }

    /// <summary>
    /// 擷取視窗；指定 <paramref name="region"/>（螢幕實體像素座標）時只保留視窗內的那一塊。
    /// 回傳實際寫入的影像大小。
    /// </summary>
    public static Size CaptureWindow(nint windowHandle, string path, Rectangle? region = null)
    {
        DpiAwareness.Ensure();
        if (!NativeMethods.GetWindowRect(windowHandle, out NativeMethods.Rect rect))
        {
            throw new Win32Exception($"Could not read the bounds of window 0x{windowHandle:X}.");
        }

        Rectangle windowBounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        Rectangle crop = GetVisibleBounds(windowHandle);
        if (region is { } requested)
        {
            crop.Intersect(requested);
        }

        if (crop.Width <= 0 || crop.Height <= 0)
        {
            throw new InvalidOperationException($"The region to capture {region} lies outside window 0x{windowHandle:X}.");
        }

        using var whole = new Bitmap(windowBounds.Width, windowBounds.Height, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(whole))
        {
            nint hdc = graphics.GetHdc();
            try
            {
                if (!NativeMethods.PrintWindow(windowHandle, hdc, NativeMethods.PwRenderFullContent))
                {
                    throw new Win32Exception($"Window 0x{windowHandle:X} could not render itself for a screenshot.");
                }
            }
            finally
            {
                graphics.ReleaseHdc(hdc);
            }
        }

        crop.Offset(-windowBounds.Left, -windowBounds.Top);
        using Bitmap image = whole.Clone(crop, PixelFormat.Format32bppArgb);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        image.Save(path, ImageFormat.Png);
        return image.Size;
    }
}
