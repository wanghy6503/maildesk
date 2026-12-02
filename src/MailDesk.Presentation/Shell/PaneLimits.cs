namespace MailDesk.Presentation.Shell;

/// <summary>
/// 窗格尺寸的範圍與預設值。數值來自設計系統的版面 token，由外殼在組裝時提供，
/// 呈現層不重複定義一份。
/// </summary>
public readonly record struct PaneLimits(
    double FolderMinWidth,
    double FolderMaxWidth,
    double FolderDefaultWidth,
    double ListMinWidth,
    double ListMaxWidth,
    double ListDefaultWidth,
    double ReadingMinHeight,
    double ListMinHeight)
{
    public double ClampFolderWidth(double value) => Math.Clamp(value, FolderMinWidth, FolderMaxWidth);

    public double ClampListWidth(double value) => Math.Clamp(value, ListMinWidth, ListMaxWidth);

    /// <summary>
    /// 閱讀窗格在下方時的高度：清單至少保留自己的最小高度，閱讀窗格也不低於它的最小高度。
    /// 兩者都放不下時以閱讀窗格的最小高度為準，由視窗本身的最小尺寸確保不會發生。
    /// </summary>
    public double ClampReadingHeight(double value, double availableHeight)
    {
        double max = Math.Max(ReadingMinHeight, availableHeight - ListMinHeight);
        return Math.Clamp(value, ReadingMinHeight, max);
    }
}
