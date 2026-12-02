using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 強制回應的覆蓋介面必須蓋住閱讀區的網頁內容。瀏覽器畫在自己的子視窗上，預設會蓋在 WPF 的任何元素之上，
/// 因此開啟覆蓋介面之前要先把網頁區換成靜態畫面。這裡以閱讀區的像素變化來驗證：
/// 開啟後該處被遮罩壓暗，關閉後回到原本的樣子。
/// </summary>
public sealed class ShellOverlayTests
{
    /// <summary>取樣範圍：主視窗寬度 70% 到 95%、高度 30% 到 60%，落在閱讀區的內容中。</summary>
    private static readonly RectangleF ReadingSample = new(0.70f, 0.30f, 0.25f, 0.30f);

    [Fact]
    public void The_command_palette_covers_the_web_content_and_the_content_comes_back_after_it_closes()
    {
        var options = new AppLaunchOptions
        {
            Theme = AppTheme.Light,
            ExtraArguments = ["--sample-data"],
            PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).Prepare,
        };

        using AppSession session = AppSession.Launch(options);
        var shell = new Shell(session);
        try
        {
            shell.SelectRow(0);
            shell.WaitForThread();
            double before = MeanBrightness(shell.Capture("overlay-before"));

            shell.InvokeMenuCommand(ShellIds.More, ShellIds.CommandPaletteCommand);
            session.FindElement(ShellIds.CommandPalette);
            double covered = MeanBrightness(shell.Capture("overlay-covered"));

            shell.CloseOverlay(ShellIds.CommandPaletteClose, ShellIds.CommandPalette);
            double after = MeanBrightness(shell.Capture("overlay-after"));

            // 遮罩把閱讀區明顯壓暗；關閉之後回到開啟前的亮度
            Assert.True(before - covered > 8, $"The reading area was not dimmed by the overlay (before {before:0.0}, covered {covered:0.0}).");
            Assert.True(Math.Abs(after - before) < 2, $"The reading area did not come back after the overlay closed (before {before:0.0}, after {after:0.0}).");

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("overlay");
            throw;
        }
    }

    /// <summary>截圖中閱讀區取樣範圍的平均亮度（0 到 255）。</summary>
    private static double MeanBrightness(string path)
    {
        using var image = new Bitmap(path);
        var area = Rectangle.Intersect(
            new Rectangle(
                (int)(image.Width * ReadingSample.X),
                (int)(image.Height * ReadingSample.Y),
                (int)(image.Width * ReadingSample.Width),
                (int)(image.Height * ReadingSample.Height)),
            new Rectangle(Point.Empty, image.Size));
        Assert.True(area.Width > 0 && area.Height > 0, $"The sample area lies outside {path}.");

        BitmapData data = image.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        int[] pixels = new int[data.Width * data.Height];
        try
        {
            for (int row = 0; row < data.Height; row++)
            {
                Marshal.Copy(data.Scan0 + (row * data.Stride), pixels, row * data.Width, data.Width);
            }
        }
        finally
        {
            image.UnlockBits(data);
        }

        double total = 0;
        foreach (int pixel in pixels)
        {
            total += ((pixel >> 16) & 0xFF) + ((pixel >> 8) & 0xFF) + (pixel & 0xFF);
        }

        return total / (pixels.Length * 3);
    }
}
