using MailDesk.Presentation.Windows;

namespace MailDesk.Presentation.Tests.Windows;

/// <summary>假的螢幕配置：測試不讀取也不改變這台電腦的螢幕設定。</summary>
internal static class Screens
{
    /// <summary>主要螢幕 1920×1080、100%，底部 40 像素是工作列。</summary>
    public static DisplayScreen Primary100 { get; } = Screen(0, 0, 1920, 1080, 1, primary: true);

    /// <summary>右側同樣大小、100% 的第二台螢幕。</summary>
    public static DisplayScreen Right100 { get; } = Screen(1920, 0, 1920, 1080, 1, primary: false);

    /// <summary>右側 3840×2160、150% 的第二台螢幕，底部 60 像素是工作列。</summary>
    public static DisplayScreen Right150 { get; } = new(new PixelRect(1920, 0, 3840, 2160), new PixelRect(1920, 0, 3840, 2100), 1.5, IsPrimary: false);

    /// <summary>一台底部有 40 像素工作列的螢幕。</summary>
    public static DisplayScreen Screen(double left, double top, double width, double height, double scale, bool primary) =>
        new(new PixelRect(left, top, width, height), new PixelRect(left, top, width, height - 40), scale, primary);

    /// <summary>位置以 100% 換算的螢幕配置。</summary>
    public static DisplayLayout Layout(params DisplayScreen[] screens) => new(screens, positionScale: 1);
}
