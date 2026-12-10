using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Presentation.Reading;

/// <summary>
/// 討論串標頭要顯示的標籤。只有使用標籤的帳號有標籤；排除目前檢視的標籤（統一收件匣是收件匣標籤、
/// 寄件備份是寄件備份標籤、標籤檢視是那個標籤）、垃圾郵件、垃圾桶，以及資料夾窗格不顯示的系統標籤。
/// 名稱與順序都與資料夾窗格相同。
/// </summary>
public static class ThreadHeaderLabels
{
    /// <param name="labels">討論串的郵件帶有的標籤。</param>
    /// <param name="view">決定「目前檢視的標籤」的檢視。</param>
    /// <param name="folders">
    /// 討論串所屬帳號的資料夾樹（資料夾窗格的快照）。不顯示的系統標籤（例如 Gmail 的重要郵件）不在其中，
    /// 所以只顯示也在這裡的標籤。
    /// </param>
    /// <returns>要顯示的標籤名稱，依資料夾窗格的順序；沒有時是空的。</returns>
    public static IReadOnlyList<string> Visible(IReadOnlyList<ThreadLabel> labels, MailboxView view, IReadOnlyList<MailFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(folders);
        if (labels.Count == 0)
        {
            return [];
        }

        HashSet<FolderId> carried = [.. labels.Select(label => label.Id)];
        return
        [
            .. Flatten(folders)
                .Where(folder => folder.IsLabel
                    && carried.Contains(folder.Id)
                    && folder.Role is not (FolderRole.Junk or FolderRole.Trash)
                    && !IsCurrent(folder, view))
                .Select(FolderNodeViewModel.DisplayName),
        ];
    }

    private static bool IsCurrent(MailFolder label, MailboxView view) => view.Kind switch
    {
        MailboxViewKind.UnifiedInbox => label.Role == FolderRole.Inbox,
        MailboxViewKind.Sent => label.Role == FolderRole.Sent,
        MailboxViewKind.Label => view.Folder == label.Id,
        _ => false,
    };

    private static IEnumerable<MailFolder> Flatten(IEnumerable<MailFolder> folders) =>
        folders.SelectMany(folder => Flatten(folder.Children).Prepend(folder));
}
