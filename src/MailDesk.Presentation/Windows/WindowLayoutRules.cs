using MailDesk.Presentation.Shell;

namespace MailDesk.Presentation.Windows;

/// <summary>開著的視窗在螢幕上的樣子。</summary>
/// <param name="Bounds">一般狀態（不是最大化或最小化）時的範圍，實體像素。</param>
/// <param name="Scale">視窗目前所在螢幕的縮放比例。</param>
/// <param name="IsMaximized">是否最大化。</param>
public sealed record WindowSnapshot(PixelRect Bounds, double Scale, bool IsMaximized);

/// <summary>視窗的尺寸限制，單位是與縮放無關的單位（100% 時等於像素）。</summary>
/// <param name="MinWidth">最小寬度。</param>
/// <param name="MinHeight">最小高度。</param>
/// <param name="TitleBarHeight">標題列高度：判斷使用者是否還抓得到視窗。</param>
public sealed record WindowSizeLimits(double MinWidth, double MinHeight, double TitleBarHeight);

/// <summary>新開的視窗要放的位置。</summary>
/// <param name="Left">左緣，實體像素。</param>
/// <param name="Top">上緣，實體像素。</param>
/// <param name="Width">寬度，與縮放無關的單位。</param>
/// <param name="Height">高度，與縮放無關的單位。</param>
/// <param name="IsMaximized">是否以最大化顯示（範圍是還原後的大小）。</param>
public sealed record WindowTarget(double Left, double Top, double Width, double Height, bool IsMaximized);

/// <summary>
/// 主視窗以外的視窗的位置規則，寫成不依賴真實螢幕的純函式：保存時的換算、還原時的可見範圍檢查，以及同類視窗的錯開。
/// </summary>
/// <remarks>
/// 保存的格式沿用 <see cref="WindowPlacement"/>：位置以 <see cref="DisplayLayout.PositionScale"/> 換算（所有螢幕共用同一個座標），
/// 大小以視窗所在螢幕的縮放比例換算成與縮放無關的單位，所以在不同 DPI 的螢幕之間移動之後還原，大小不會放大或縮小。
/// 這與既有的保存值相容：單一縮放比例下兩者是同一個數值。
/// </remarks>
public static class WindowLayoutRules
{
    /// <summary>同類視窗已經開著時，新開的視窗相對於最後開啟的那一個往右下錯開這麼多（與縮放無關的單位）。</summary>
    public const double CascadeStep = 24;

    /// <summary>把開著的視窗換算成要保存的位置。</summary>
    public static WindowPlacement Capture(WindowSnapshot window, DisplayLayout layout)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(layout);
        return new WindowPlacement
        {
            Left = window.Bounds.Left / layout.PositionScale,
            Top = window.Bounds.Top / layout.PositionScale,
            Width = window.Bounds.Width / window.Scale,
            Height = window.Bounds.Height / window.Scale,
            IsMaximized = window.IsMaximized,
        };
    }

    /// <summary>
    /// 把保存的位置調整成在目前的螢幕配置下抓得到：標題列至少有一部分落在某一台螢幕的工作區內就維持原位，
    /// 否則置中在 <paramref name="fallback"/> 的工作區。大小不小於最小尺寸，也不超過所在（或置中所在）螢幕的工作區。
    /// </summary>
    /// <param name="saved">保存的位置；四個數值不齊全時回傳 <see langword="null"/>，代表交給作業系統決定。</param>
    /// <param name="layout">目前的螢幕配置。</param>
    /// <param name="fallback">位置抓不到時置中的螢幕：主視窗所在的螢幕，主視窗隱藏時為主要螢幕。</param>
    /// <param name="limits">視窗的尺寸限制。</param>
    public static WindowTarget? Restore(WindowPlacement? saved, DisplayLayout layout, DisplayScreen fallback, WindowSizeLimits limits)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(fallback);
        ArgumentNullException.ThrowIfNull(limits);
        if (saved is not { HasBounds: true })
        {
            return null;
        }

        double left = saved.Left!.Value * layout.PositionScale;
        double top = saved.Top!.Value * layout.PositionScale;
        double width = Math.Max(saved.Width!.Value, limits.MinWidth);
        double height = Math.Max(saved.Height!.Value, limits.MinHeight);

        DisplayScreen? host = ScreenUnderTitleBar(left, top, width, limits.TitleBarHeight, layout);
        DisplayScreen target = host ?? fallback;
        (width, height) = FitSize(width, height, target, limits);
        if (host is null)
        {
            left = target.WorkArea.Left + ((target.WorkArea.Width - (width * target.Scale)) / 2);
            top = target.WorkArea.Top + ((target.WorkArea.Height - (height * target.Scale)) / 2);
        }

        return new WindowTarget(left, top, width, height, saved.IsMaximized);
    }

    /// <summary>
    /// 同類視窗已經開著時新視窗的位置：相對於最後開啟的那一個往右下錯開 <see cref="CascadeStep"/>（依它所在螢幕的縮放換算）；
    /// 錯開之後超出那台螢幕的工作區時改放在工作區的左上角。大小與最大化狀態是這類視窗記住的那一組，還沒有記住時沿用最後開啟的那一個。
    /// </summary>
    /// <param name="lastOpened">最後開啟、仍然開著的同類視窗。</param>
    /// <param name="saved">這類視窗保存的位置；沒有時為 <see langword="null"/>。</param>
    /// <param name="layout">目前的螢幕配置。</param>
    /// <param name="fallback">最後開啟的視窗已經不在任何螢幕上時使用的螢幕。</param>
    /// <param name="limits">視窗的尺寸限制。</param>
    public static WindowTarget Cascade(WindowSnapshot lastOpened, WindowPlacement? saved, DisplayLayout layout, DisplayScreen fallback, WindowSizeLimits limits)
    {
        ArgumentNullException.ThrowIfNull(lastOpened);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(fallback);
        ArgumentNullException.ThrowIfNull(limits);

        DisplayScreen screen = layout.ScreenOf(lastOpened.Bounds) ?? fallback;
        bool remembered = saved is { HasBounds: true };
        double width = Math.Max(remembered ? saved!.Width!.Value : lastOpened.Bounds.Width / lastOpened.Scale, limits.MinWidth);
        double height = Math.Max(remembered ? saved!.Height!.Value : lastOpened.Bounds.Height / lastOpened.Scale, limits.MinHeight);
        (width, height) = FitSize(width, height, screen, limits);

        double step = CascadeStep * screen.Scale;
        double left = lastOpened.Bounds.Left + step;
        double top = lastOpened.Bounds.Top + step;
        if (!screen.WorkArea.Contains(new PixelRect(left, top, width * screen.Scale, height * screen.Scale)))
        {
            left = screen.WorkArea.Left;
            top = screen.WorkArea.Top;
        }

        return new WindowTarget(left, top, width, height, remembered ? saved!.IsMaximized : lastOpened.IsMaximized);
    }

    /// <summary>
    /// 判斷依據是每一台螢幕的工作區，不是所有螢幕的外接矩形：螢幕大小不同或錯位時，外接矩形包含沒有任何螢幕的空白，
    /// 標題列落在那裡時使用者其實抓不到視窗。標題列的實體大小依候選螢幕的縮放換算。
    /// </summary>
    private static DisplayScreen? ScreenUnderTitleBar(double left, double top, double width, double titleBarHeight, DisplayLayout layout)
    {
        foreach (DisplayScreen screen in layout.Screens)
        {
            var titleBar = new PixelRect(left, top, width * screen.Scale, titleBarHeight * screen.Scale);
            if (titleBar.Intersects(screen.WorkArea))
            {
                return screen;
            }
        }

        return null;
    }

    private static (double Width, double Height) FitSize(double width, double height, DisplayScreen screen, WindowSizeLimits limits) =>
        (Math.Min(width, Math.Max(limits.MinWidth, screen.WorkArea.Width / screen.Scale)),
         Math.Min(height, Math.Max(limits.MinHeight, screen.WorkArea.Height / screen.Scale)));
}
