using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Presentation.Operations;

/// <summary>移動選擇器中的一個目的地。</summary>
/// <param name="Id">集合。</param>
/// <param name="Name">顯示名稱；有角色的集合用角色的在地化名稱。</param>
/// <param name="Path">完整路徑，最上層的集合與名稱相同；搜尋同時比對名稱與它。</param>
/// <param name="IsLabel">是標籤而不是資料夾；決定送出的是移到標籤還是移到資料夾。</param>
public sealed record MoveTarget(FolderId Id, string Name, string Path, bool IsLabel);

/// <summary>
/// 依 6.15 第 3 點挑出可以作為移動目的地的集合：帳號的收件匣、封存、垃圾郵件、垃圾桶與一般資料夾；
/// 使用標籤的帳號是收件匣、所有郵件、垃圾郵件、垃圾桶與一般標籤。排除目前的集合、寄件備份與草稿。
/// </summary>
public static class MoveTargets
{
    /// <param name="collections">帳號最上層的資料夾與標籤，依顯示順序。</param>
    /// <param name="usesLabels">帳號使用標籤。</param>
    /// <param name="current">目前的集合；跨帳號的檢視沒有，傳 <see langword="null"/>。</param>
    /// <returns>目的地，依資料夾樹的顯示順序，上層在子項之前。</returns>
    public static IReadOnlyList<MoveTarget> For(IReadOnlyList<MailFolder> collections, bool usesLabels, FolderId? current)
    {
        ArgumentNullException.ThrowIfNull(collections);
        string separator = StringTable.For<MailOperationStrings>()["PathSeparator"];
        var targets = new List<MoveTarget>();
        Collect(collections, string.Empty);
        return targets;

        void Collect(IReadOnlyList<MailFolder> folders, string prefix)
        {
            foreach (MailFolder folder in folders)
            {
                string name = FolderNodeViewModel.DisplayName(folder);
                string path = prefix.Length == 0 ? name : prefix + separator + name;
                if (Accepts(folder, usesLabels) && folder.Id != current)
                {
                    targets.Add(new MoveTarget(folder.Id, name, path, folder.IsLabel));
                }

                Collect(folder.Children, path);
            }
        }
    }

    /// <summary>目的地比對：名稱或完整路徑含有輸入的文字，不分大小寫；空白的文字接受全部。</summary>
    public static IReadOnlyList<MoveTarget> Matching(IReadOnlyList<MoveTarget> targets, string text)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(text);
        string trimmed = text.Trim();
        return trimmed.Length == 0
            ? targets
            : [.. targets.Where(target =>
                target.Name.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase)
                || target.Path.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase))];
    }

    /// <summary>
    /// 寄件備份與草稿不是搬移的目的地；使用標籤的帳號只接受有角色的集合與一般標籤，
    /// 一般資料夾在那裡不是搬移的目的地。
    /// </summary>
    private static bool Accepts(MailFolder folder, bool usesLabels) => folder.Role switch
    {
        FolderRole.Sent or FolderRole.Drafts => false,
        FolderRole.General => !usesLabels || folder.IsLabel,
        _ => true,
    };
}
