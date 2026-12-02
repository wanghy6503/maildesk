namespace MailDesk.Presentation.Shell;

/// <summary>一塊矩形區域，單位與視窗位置相同。</summary>
public readonly record struct ScreenArea(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;

    public double Bottom => Top + Height;
}

/// <summary>
/// 視窗位置與大小，保存在設定的 <see cref="SectionName"/> 區段。還沒有保存過時每個值都是 null，
/// 由作業系統決定第一次的位置。
/// </summary>
public sealed record WindowPlacement
{
    public const string SectionName = "window";

    public double? Left { get; init; }

    public double? Top { get; init; }

    public double? Width { get; init; }

    public double? Height { get; init; }

    public bool IsMaximized { get; init; }

    /// <summary>四個數值都有才算是可以還原的位置。</summary>
    public bool HasBounds => Left is not null && Top is not null && Width is not null && Height is not null;
}

/// <summary>視窗位置還原的規則，寫成不依賴真實螢幕的純函式。</summary>
public static class WindowPlacements
{
    /// <summary>
    /// 把保存的位置調整成在目前的螢幕配置下抓得到。判斷依據是每一台螢幕的工作區，不是所有螢幕的外接矩形：
    /// 螢幕大小不同或錯位時，外接矩形包含沒有任何螢幕的空白，工作列佔用的區域也在其中，
    /// 標題列落在那些地方時使用者其實抓不到視窗。
    /// </summary>
    /// <remarks>
    /// 標題列只要有一部分落在某一台螢幕的工作區內就維持原位，否則置中在主要螢幕的工作區。
    /// 大小限制在最小尺寸與標題列所在（或置中所在）的那個工作區之間。
    /// </remarks>
    /// <param name="saved">保存的位置；四個數值不齊全時回傳 null，代表交給作業系統決定。</param>
    /// <param name="workAreas">目前連接的每一台螢幕扣掉工作列的區域。</param>
    /// <param name="primaryWorkArea">主要螢幕扣掉工作列的區域。</param>
    /// <param name="minWidth">視窗的最小寬度。</param>
    /// <param name="minHeight">視窗的最小高度。</param>
    /// <param name="titleBarHeight">標題列高度，判斷是否還抓得到視窗。</param>
    public static WindowPlacement? Restore(
        WindowPlacement? saved,
        IReadOnlyList<ScreenArea> workAreas,
        ScreenArea primaryWorkArea,
        double minWidth,
        double minHeight,
        double titleBarHeight)
    {
        ArgumentNullException.ThrowIfNull(workAreas);
        if (saved is null || !saved.HasBounds)
        {
            return null;
        }

        double width = Math.Max(saved.Width!.Value, minWidth);
        double height = Math.Max(saved.Height!.Value, minHeight);
        double left = saved.Left!.Value;
        double top = saved.Top!.Value;

        ScreenArea? host = FindWorkAreaUnderTitleBar(left, top, width, titleBarHeight, workAreas);
        ScreenArea target = host ?? primaryWorkArea;
        width = Math.Min(width, Math.Max(minWidth, target.Width));
        height = Math.Min(height, Math.Max(minHeight, target.Height));

        if (host is null)
        {
            left = primaryWorkArea.Left + ((primaryWorkArea.Width - width) / 2);
            top = primaryWorkArea.Top + ((primaryWorkArea.Height - height) / 2);
        }

        return saved with { Left = left, Top = top, Width = width, Height = height };
    }

    private static ScreenArea? FindWorkAreaUnderTitleBar(
        double left,
        double top,
        double width,
        double titleBarHeight,
        IReadOnlyList<ScreenArea> workAreas)
    {
        foreach (ScreenArea area in workAreas)
        {
            if (left < area.Right && left + width > area.Left && top < area.Bottom && top + titleBarHeight > area.Top)
            {
                return area;
            }
        }

        return null;
    }
}
