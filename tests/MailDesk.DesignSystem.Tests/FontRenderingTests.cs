using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MailDesk.DesignSystem.Tests;

/// <summary>
/// 介面字族在 WPF 中的實際呈現。可變字型的字重若沒有被 WPF 正確選用，標準字與半粗體看起來會一樣；
/// 中文字元沒有退回正黑體時，會改用系統隨意挑選的中文字型。
/// </summary>
public sealed class FontRenderingTests
{
    private const int Width = 640;
    private const int Height = 64;
    private const string Latin = "MailDesk Subject line";
    private const string Chinese = "郵件主旨寄件者";

    private static readonly string UiFamily = string.Join(", ", Repository.Tokens.UiFontFamily.Where(family => family != "sans-serif"));

    [Fact]
    public void First_ui_family_has_a_real_semibold_face()
    {
        (StyleSimulations Simulations, double Weight) face = WpfThread.Invoke(_ =>
        {
            var typeface = new Typeface(new FontFamily(Repository.Tokens.UiFontFamily[0]), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            Assert.True(typeface.TryGetGlyphTypeface(out GlyphTypeface glyphs), $"{Repository.Tokens.UiFontFamily[0]} is not installed.");
            return (glyphs.StyleSimulations, glyphs.Weight.ToOpenTypeWeight());
        });

        Assert.Equal(StyleSimulations.None, face.Simulations);
        Assert.Equal(600, face.Weight);
    }

    [Fact]
    public void Semibold_latin_text_carries_clearly_more_ink_than_regular()
    {
        double ratio = WpfThread.Invoke(_ => (double)Ink(Render(UiFamily, Latin, FontWeights.SemiBold)) / Ink(Render(UiFamily, Latin, FontWeights.Normal)));

        Assert.True(ratio > 1.2, $"Semibold carries only {ratio:F2} times the ink of regular.");
    }

    [Fact]
    public void Chinese_text_falls_back_to_JhengHei_UI()
    {
        // 退回的字型沿用第一個字族的基線，所以只比較字形本身（裁掉四周空白後的像素）
        (string Ui, string JhengHei, string YaHei) shapes = WpfThread.Invoke(_ => (
            Shape(Render(UiFamily, Chinese, FontWeights.Normal)),
            Shape(Render("Microsoft JhengHei UI", Chinese, FontWeights.Normal)),
            Shape(Render("Microsoft YaHei UI", Chinese, FontWeights.Normal))));

        Assert.Equal(shapes.JhengHei, shapes.Ui);
        Assert.NotEqual(shapes.YaHei, shapes.Ui);
    }

    private static byte[] Render(string family, string text, FontWeight weight)
    {
        var formatted = new FormattedText(text, CultureInfo.GetCultureInfo("zh-TW"), FlowDirection.LeftToRight,
            new Typeface(new FontFamily(family), FontStyles.Normal, weight, FontStretches.Normal), 28, Brushes.Black, 1.0);
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, Width, Height));
            context.DrawText(formatted, new Point(4, 4));
        }

        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        byte[] pixels = new byte[Width * Height * 4];
        bitmap.CopyPixels(pixels, Width * 4, 0);
        return pixels;
    }

    private static long Ink(byte[] pixels)
    {
        long ink = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            ink += 255 - pixels[i];
        }

        return ink;
    }

    private static string Shape(byte[] pixels)
    {
        int left = Width;
        int top = Height;
        int right = -1;
        int bottom = -1;
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                if (pixels[((y * Width) + x) * 4] < 250)
                {
                    (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y), Math.Max(bottom, y));
                }
            }
        }

        var shape = new System.Text.StringBuilder();
        for (int y = top; y <= bottom; y++)
        {
            for (int x = left; x <= right; x++)
            {
                shape.Append(pixels[((y * Width) + x) * 4].ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(shape.ToString())));
    }
}
