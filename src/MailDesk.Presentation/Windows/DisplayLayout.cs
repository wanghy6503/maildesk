namespace MailDesk.Presentation.Windows;

/// <summary>以實體像素表示的矩形，座標是虛擬桌面的座標（主要螢幕的左上角是原點）。</summary>
public readonly record struct PixelRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;

    public double Bottom => Top + Height;

    /// <summary>兩個矩形有重疊的面積（只碰到邊不算）。</summary>
    public bool Intersects(PixelRect other) =>
        Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;

    /// <summary><paramref name="other"/> 整個落在這個矩形之內（邊界重合也算）。</summary>
    public bool Contains(PixelRect other) =>
        other.Left >= Left && other.Top >= Top && other.Right <= Right && other.Bottom <= Bottom;

    /// <summary>點落在這個矩形之內（左上邊界包含、右下邊界不包含）。</summary>
    public bool Contains(double x, double y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

/// <summary>一台螢幕。</summary>
/// <param name="Bounds">整個螢幕的範圍。</param>
/// <param name="WorkArea">扣掉工作列等系統保留區域之後的範圍。</param>
/// <param name="Scale">螢幕的縮放比例（DPI 除以 96）；1 代表 100%。</param>
/// <param name="IsPrimary">是否為主要螢幕。</param>
public sealed record DisplayScreen(PixelRect Bounds, PixelRect WorkArea, double Scale, bool IsPrimary);

/// <summary>
/// 目前連接的螢幕配置。由外觀層讀取真實的螢幕，測試以假的螢幕清單建立。
/// </summary>
/// <remarks>
/// 保存的位置以 <see cref="PositionScale"/> 換算：位置除以它保存、乘以它還原，所以所有螢幕共用同一個連續的座標，
/// 跨越不同 DPI 的螢幕也不會錯位；大小則以視窗所在螢幕的 <see cref="DisplayScreen.Scale"/> 換算成與縮放無關的單位保存。
/// </remarks>
public sealed class DisplayLayout
{
    /// <param name="screens">至少一台螢幕。</param>
    /// <param name="positionScale">保存的位置與實體像素之間的比例，通常是系統的縮放比例（主要螢幕登入時的 DPI 除以 96）。</param>
    /// <exception cref="ArgumentException">沒有任何螢幕，或比例不是正數。</exception>
    public DisplayLayout(IReadOnlyList<DisplayScreen> screens, double positionScale)
    {
        ArgumentNullException.ThrowIfNull(screens);
        if (screens.Count == 0)
        {
            throw new ArgumentException("At least one screen is required.", nameof(screens));
        }

        if (!(positionScale > 0))
        {
            throw new ArgumentException("The position scale must be positive.", nameof(positionScale));
        }

        Screens = screens;
        PositionScale = positionScale;
    }

    public IReadOnlyList<DisplayScreen> Screens { get; }

    public double PositionScale { get; }

    /// <summary>主要螢幕；清單中沒有標為主要的螢幕時是第一台。</summary>
    public DisplayScreen Primary => Screens.FirstOrDefault(screen => screen.IsPrimary) ?? Screens[0];

    /// <summary>
    /// 視窗所在的螢幕：與視窗重疊面積最大的那一台；完全沒有重疊時為 <see langword="null"/>。
    /// </summary>
    public DisplayScreen? ScreenOf(PixelRect window)
    {
        DisplayScreen? best = null;
        double bestArea = 0;
        foreach (DisplayScreen screen in Screens)
        {
            double width = Math.Min(window.Right, screen.Bounds.Right) - Math.Max(window.Left, screen.Bounds.Left);
            double height = Math.Min(window.Bottom, screen.Bounds.Bottom) - Math.Max(window.Top, screen.Bounds.Top);
            if (width > 0 && height > 0 && width * height > bestArea)
            {
                best = screen;
                bestArea = width * height;
            }
        }

        return best;
    }
}
