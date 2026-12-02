using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Shell;

/// <summary>
/// 版面偏好，保存在設定的 <see cref="SectionName"/> 區段。寬度為 null 代表沿用設計系統的預設尺寸，
/// 只有使用者實際調整過才會寫入數值。
/// </summary>
public sealed record LayoutPreferences
{
    public const string SectionName = "layout";

    public ReadingPanePosition ReadingPane { get; init; }

    /// <summary>資料夾窗格是否展開。視窗變窄時的自動收合不會改寫這個值。</summary>
    public bool IsFolderPaneExpanded { get; init; } = true;

    public double? FolderPaneWidth { get; init; }

    public double? ListPaneWidth { get; init; }

    /// <summary>閱讀窗格在下方時的高度。</summary>
    public double? ReadingPaneHeight { get; init; }
}
