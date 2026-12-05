namespace MailDesk.Desktop.Compose;

/// <summary>
/// 編輯器的右鍵選單：使用瀏覽器自己的選單（拼字建議只有瀏覽器提供），但只保留剪下、複製、貼上、全選與拼字建議，
/// 其他預設項目（例如另存、列印、檢查、表情符號、貼上為純文字）一律移除；分隔線只留在保留的項目之間。
/// </summary>
public static class ComposeContextMenu
{
    /// <summary>保留的項目名稱（瀏覽器回報的、不在地化的名稱）。</summary>
    public static IReadOnlySet<string> KeptNames { get; } = new HashSet<string>(StringComparer.Ordinal) { "cut", "copy", "paste", "selectAll", "spellCheck" };

    /// <summary>決定保留哪些項目。</summary>
    /// <param name="items">瀏覽器選單的項目：名稱與是否為分隔線，依顯示的順序。</param>
    /// <returns>保留的項目的索引，依原本的順序；開頭、結尾與連續的分隔線不保留。</returns>
    public static IReadOnlyList<int> Kept(IReadOnlyList<(string Name, bool IsSeparator)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        List<int> kept = [];
        int? separator = null;
        for (int index = 0; index < items.Count; index++)
        {
            (string name, bool isSeparator) = items[index];
            if (isSeparator)
            {
                if (kept.Count > 0)
                {
                    separator ??= index;
                }

                continue;
            }

            if (!KeptNames.Contains(name))
            {
                continue;
            }

            if (separator is { } pending)
            {
                kept.Add(pending);
                separator = null;
            }

            kept.Add(index);
        }

        return kept;
    }
}
