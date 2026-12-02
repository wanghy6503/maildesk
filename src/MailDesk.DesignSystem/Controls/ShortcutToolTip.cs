using System.Globalization;
using System.Text;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 「命令名稱加快捷鍵」的工具提示內容。把它設為控制項的 <c>ToolTip</c>，設計系統的資料範本會把名稱與快捷鍵排成一列；
/// 沒有快捷鍵時只顯示名稱。兩段文字都由呼叫端提供。
/// </summary>
public sealed record ShortcutToolTip(string Label, string? Shortcut = null)
{
    /// <summary>輔助技術讀到的工具提示文字。</summary>
    public override string ToString() =>
        string.IsNullOrEmpty(Shortcut) ? Label : string.Format(CultureInfo.CurrentCulture, CompositeFormat.Parse(ControlStrings.LabelWithShortcut), Label, Shortcut);
}
