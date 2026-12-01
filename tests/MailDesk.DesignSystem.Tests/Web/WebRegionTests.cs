using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MailDesk.DesignSystem.Web;

namespace MailDesk.DesignSystem.Tests.Web;

/// <summary>
/// 不需要瀏覽器的部分：沒有瀏覽器（尚未載入或已卸載）的網頁區被蓋住時以頁面底色填滿。
/// 需要真實瀏覽器與畫面像素的行為在網頁區的瀏覽器測試中驗證。
/// </summary>
public sealed class WebRegionTests
{
    [Fact]
    public void Covering_a_region_without_a_browser_fills_it_with_the_page_surface_and_repeated_calls_have_no_extra_effect()
    {
        (bool completed, bool sameRequest, bool coveredWhileHeld, Color[] pixels, Color surface, bool coveredAfterRelease) = WpfThread.Invoke(_ =>
        {
            var region = new WebRegion();
            region.Measure(new Size(120, 80));
            region.Arrange(new Rect(0, 0, 120, 80));

            Task first = region.CoverAsync();
            Task second = region.CoverAsync();
            bool covered = region.IsCovered;
            region.UpdateLayout();

            var bitmap = new RenderTargetBitmap(120, 80, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(region);
            byte[] buffer = new byte[120 * 80 * 4];
            bitmap.CopyPixels(buffer, 120 * 4, 0);
            Color[] sampled = [.. new[] { (2, 2), (60, 40), (117, 77) }.Select(point =>
            {
                int offset = ((point.Item2 * 120) + point.Item1) * 4;
                return Color.FromArgb(buffer[offset + 3], buffer[offset + 2], buffer[offset + 1], buffer[offset]);
            })];

            region.Uncover();
            region.Uncover();
            return (first.IsCompletedSuccessfully, ReferenceEquals(first, second), covered, sampled,
                (Color)Application.Current.FindResource("Md.Color.Surface.Content"), region.IsCovered);
        });

        // 沒有瀏覽器時沒有畫面可以擷取，蓋住立即完成，畫面是頁面底色而不是空白
        Assert.True(completed);
        Assert.True(sameRequest);
        Assert.True(coveredWhileHeld);
        Assert.All(pixels, pixel => Assert.Equal(surface, pixel));
        Assert.False(coveredAfterRelease);
    }

    [Fact]
    public void Without_a_browser_focus_requests_do_nothing()
    {
        (bool focused, bool movedOut, bool focusInContent, bool hasBrowser) = WpfThread.Invoke(_ =>
        {
            var region = new WebRegion();
            return (region.FocusContent(), region.MoveFocusOutOfContent(System.Windows.Input.FocusNavigationDirection.Next),
                region.IsKeyboardFocusInContent, region.CoreWebView2 is not null);
        });

        Assert.False(focused);
        Assert.False(movedOut);
        Assert.False(focusInContent);
        Assert.False(hasBrowser);
    }
}
