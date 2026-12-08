using System.Text;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.CommandPalette;

/// <summary>命令面板中的一列：開啟面板當下的標題、分類、快捷鍵文字與可用性。</summary>
public sealed record CommandPaletteItem(
    string CommandId,
    string Title,
    string Category,
    string ShortcutText,
    bool IsAvailable,
    string? UnavailableReason)
{
    private static readonly StringTable Text = StringTable.For<CommandPaletteStrings>();

    private readonly string _initials = Initials(Title);

    /// <summary>
    /// 螢幕助讀程式念出來的名稱：命令的標題，有快捷鍵時連快捷鍵一起念出來。
    /// 清單項目的預設名稱會是整個資料物件的文字，對使用者沒有意義，因此一律改用這個。
    /// </summary>
    public string AutomationName { get; } = string.IsNullOrEmpty(ShortcutText)
        ? Title
        : Text.Format("ItemWithShortcut", Title, ShortcutText);

    /// <summary>
    /// 篩選的一個詞：標題或分類含有這段文字，或標題各個詞的首字母以它開頭（例如以 <c>rp</c> 找到 <c>Reading pane: Right</c>）。不分大小寫。
    /// </summary>
    internal bool Matches(string term) =>
        Title.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Category.Contains(term, StringComparison.OrdinalIgnoreCase)
        || _initials.StartsWith(term, StringComparison.OrdinalIgnoreCase);

    private static string Initials(string title)
    {
        StringBuilder initials = new();
        bool atWordStart = true;
        foreach (char character in title)
        {
            if (!char.IsLetterOrDigit(character))
            {
                atWordStart = true;
            }
            else if (atWordStart)
            {
                initials.Append(character);
                atWordStart = false;
            }
        }

        return initials.ToString();
    }
}
