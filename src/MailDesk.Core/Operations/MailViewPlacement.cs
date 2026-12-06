using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Operations;

/// <summary>
/// 檢視相對於一個帳號的位置。策略與可用性都以它判斷，而不是直接看檢視的種類：
/// 使用標籤的帳號中，收件匣、寄件備份與草稿是有角色的標籤、所有郵件是角色為封存的資料夾，
/// 光看種類分不出它們，必須問帳號。
/// </summary>
public enum MailViewPlacement
{
    /// <summary>統一收件匣，或帳號的收件匣。</summary>
    Inbox,

    /// <summary>一般資料夾。</summary>
    GeneralFolder,

    /// <summary>一般標籤。</summary>
    Label,

    /// <summary>封存資料夾；使用標籤的帳號是所有郵件。</summary>
    Archive,

    /// <summary>寄件備份。</summary>
    Sent,

    /// <summary>草稿。</summary>
    Drafts,

    /// <summary>垃圾郵件。</summary>
    Junk,

    /// <summary>垃圾桶。</summary>
    Trash,

    /// <summary>星號檢視。</summary>
    Starred,

    /// <summary>所有郵件檢視；是跨帳號的檢視，不是使用標籤的帳號的所有郵件資料夾。</summary>
    AllMailView,

    /// <summary>搜尋結果，不論它底下是哪一個檢視。</summary>
    Search,
}

/// <summary>把檢視換成它相對於一個帳號的位置。</summary>
public static class MailViewPlacements
{
    /// <summary>
    /// 檢視相對於一個帳號的位置。
    /// </summary>
    /// <param name="view">檢視。</param>
    /// <param name="account">
    /// 帳號的事實。跨帳號的檢視與搜尋結果不需要它，可以傳 <see langword="null"/>；
    /// 資料夾或標籤的檢視傳 <see langword="null"/> 時無法判斷，傳回 <see langword="null"/>。
    /// </param>
    /// <returns>位置；檢視指名的集合不屬於這個帳號時為 <see langword="null"/>。</returns>
    public static MailViewPlacement? Of(MailboxView view, AccountFacts? account)
    {
        ArgumentNullException.ThrowIfNull(view);

        // 搜尋的範圍與底下的檢視無關，所以先判斷
        if (view.IsSearch)
        {
            return MailViewPlacement.Search;
        }

        switch (view.Kind)
        {
            case MailboxViewKind.UnifiedInbox:
                return MailViewPlacement.Inbox;
            case MailboxViewKind.Starred:
                return MailViewPlacement.Starred;
            case MailboxViewKind.Drafts:
                return MailViewPlacement.Drafts;
            case MailboxViewKind.Sent:
                return MailViewPlacement.Sent;
            case MailboxViewKind.AllMail:
                return MailViewPlacement.AllMailView;

            // 稍後處理與提醒的檢視跨越資料夾而且不是集合：動作的來源範圍與搜尋結果相同（封存只處理收件匣中的副本）
            case MailboxViewKind.Snoozed:
            case MailboxViewKind.Reminders:
                return MailViewPlacement.Search;
            default:
                if (account?.Find(view.Folder!.Value) is not CollectionFacts collection)
                {
                    return null;
                }

                return collection.Role switch
                {
                    FolderRole.Inbox => MailViewPlacement.Inbox,
                    FolderRole.Sent => MailViewPlacement.Sent,
                    FolderRole.Drafts => MailViewPlacement.Drafts,
                    FolderRole.Trash => MailViewPlacement.Trash,
                    FolderRole.Junk => MailViewPlacement.Junk,
                    FolderRole.Archive => MailViewPlacement.Archive,
                    _ => collection.IsLabel ? MailViewPlacement.Label : MailViewPlacement.GeneralFolder,
                };
        }
    }
}
