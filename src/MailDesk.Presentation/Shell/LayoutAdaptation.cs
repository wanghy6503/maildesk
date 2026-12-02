using MailDesk.Presentation.Settings;

namespace MailDesk.Presentation.Shell;

/// <summary>依視窗內容區寬度決定的版面。使用者保存的偏好不受影響，視窗變寬後恢復。</summary>
public enum LayoutMode
{
    /// <summary>依使用者的偏好顯示所有窗格。</summary>
    All,

    /// <summary>資料夾窗格自動收合，需要時以浮動面板開啟。</summary>
    FolderPaneCollapsed,

    /// <summary>資料夾窗格自動收合，閱讀窗格在右側時改為單一窗格。</summary>
    Narrow,
}

/// <summary>自動調整的門檻；值取自設計系統的版面 token，由外殼提供。</summary>
/// <param name="Wide">以上依偏好顯示所有窗格。</param>
/// <param name="Medium">以上只收合資料夾窗格。</param>
public readonly record struct LayoutBreakpoints(double Wide, double Medium);

/// <summary>
/// 依寬度自動調整版面的純函式。門檻值乘上字級倍率：字級放大時同樣的寬度能容納的內容變少，提早進入較窄的版面。
/// </summary>
public static class LayoutAdaptation
{
    /// <param name="contentWidth">視窗內容區的寬度。</param>
    /// <param name="textScale">字級倍率。</param>
    /// <param name="breakpoints">門檻值。</param>
    public static LayoutMode For(double contentWidth, double textScale, LayoutBreakpoints breakpoints)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(textScale);
        if (contentWidth >= breakpoints.Wide * textScale)
        {
            return LayoutMode.All;
        }

        return contentWidth >= breakpoints.Medium * textScale ? LayoutMode.FolderPaneCollapsed : LayoutMode.Narrow;
    }

    /// <summary>字級偏好對應的倍率，與設計系統的五個等級相同。</summary>
    public static double TextScale(TextSize size) => size switch
    {
        TextSize.Small => 0.9,
        TextSize.Large => 1.15,
        TextSize.ExtraLarge => 1.3,
        TextSize.Largest => 1.5,
        _ => 1.0,
    };
}
