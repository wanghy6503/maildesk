using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Operations;

/// <summary>
/// 只看檢視與帳號就能判斷的不可用原因。介面把它對應成給使用者看的文字。
/// </summary>
/// <remarks>
/// 需要讀取郵件才知道的條件（是否已讀、是否在收件匣、帳號有沒有封存資料夾）不影響可用性，
/// 執行之後才以略過的原因回報。
/// </remarks>
public enum MailActionUnavailableReason
{
    /// <summary>已經在封存的檢視中。</summary>
    AlreadyInArchiveView,

    /// <summary>已經在垃圾郵件的檢視中。</summary>
    AlreadyInJunkView,

    /// <summary>永久刪除只在垃圾桶與垃圾郵件的檢視可用。</summary>
    OnlyInTrashOrJunkView,

    /// <summary>草稿不隨討論串搬移，草稿的檢視中搬移類的動作沒有作用對象。</summary>
    DraftsView,

    /// <summary>這個檢視沒有定義「從這個檢視移除」的意義。</summary>
    NoRemoveInView,

    /// <summary>作用對象中沒有使用標籤的帳號。</summary>
    NoLabelAccount,

    /// <summary>作用對象跨多個帳號，而搬移與標籤的目的地只能屬於一個帳號。</summary>
    MultipleAccounts,

    /// <summary>作用對象都在本機封存，而這個動作需要伺服器的角色（封存、垃圾郵件、標籤，以及星號檢視以外的從檢視移除）。</summary>
    LocalArchive,
}

/// <summary>命令的可用性，以及拖放的目標會執行哪一個動作。全部是純邏輯。</summary>
public static class MailActionAvailability
{
    /// <summary>
    /// 只看檢視與作用對象所屬的帳號判斷一個動作是否可用。
    /// </summary>
    /// <param name="kind">動作。</param>
    /// <param name="view">目前的檢視。</param>
    /// <param name="accounts">
    /// 作用對象所屬的每個帳號的事實。資料夾或標籤的檢視中，檢視所屬的帳號也在其中，
    /// 因為那個檢視只顯示該帳號的討論串；作用對象是空的時候判斷不出檢視的位置，與檢視有關的條件一律視為可用，
    /// 這時候命令本來就因為沒有作用對象而不可用。
    /// </param>
    /// <returns>不可用的原因；可用時為 <see langword="null"/>。</returns>
    /// <remarks>
    /// 不包含「帳號是否可以操作」：那一條在沒有可操作的帳號時連選取什麼都不會讓命令變得可用，
    /// 由命令系統在作用對象之前判斷。
    /// </remarks>
    public static MailActionUnavailableReason? Evaluate(
        MailActionKind kind,
        MailboxView view,
        IReadOnlyDictionary<AccountId, AccountFacts> accounts)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(accounts);

        AccountFacts? owner = view.Account is AccountId id && accounts.TryGetValue(id, out AccountFacts? facts) ? facts : null;
        MailViewPlacement? placement = MailViewPlacements.Of(view, owner);

        // 本機封存沒有伺服器的角色，它的討論串只能標記、搬移到本機封存的資料夾與永久刪除
        if (accounts.Count > 0 && accounts.Values.All(account => account.IsLocalArchive) && NeedsServer(kind, placement))
        {
            return MailActionUnavailableReason.LocalArchive;
        }

        switch (kind)
        {
            case MailActionKind.Archive when placement == MailViewPlacement.Archive:
                return MailActionUnavailableReason.AlreadyInArchiveView;
            case MailActionKind.MarkJunk when placement == MailViewPlacement.Junk:
                return MailActionUnavailableReason.AlreadyInJunkView;
            case MailActionKind.DeletePermanently when placement is not (MailViewPlacement.Junk or MailViewPlacement.Trash):
                return MailActionUnavailableReason.OnlyInTrashOrJunkView;
            case MailActionKind.RemoveFromView when placement is MailViewPlacement.Sent or MailViewPlacement.Junk or MailViewPlacement.Trash:
                return MailActionUnavailableReason.NoRemoveInView;
            default:
                break;
        }

        if (placement == MailViewPlacement.Drafts && MovesMessages(kind))
        {
            return MailActionUnavailableReason.DraftsView;
        }

        if (NeedsLabels(kind) && !accounts.Values.Any(account => account.UsesLabels))
        {
            return MailActionUnavailableReason.NoLabelAccount;
        }

        if (NeedsOneAccount(kind) && accounts.Count > 1)
        {
            return MailActionUnavailableReason.MultipleAccounts;
        }

        return null;
    }

    /// <summary>
    /// 把討論串拖到資料夾窗格的一個集合上會執行的動作；拖到星號檢視由呼叫端以加上星號表示。
    /// </summary>
    /// <param name="destination">拖放的目標集合。</param>
    /// <param name="usesLabels">目標所屬的帳號使用標籤。</param>
    /// <returns>動作；目標不接受拖放時為 <see langword="null"/>。</returns>
    /// <remarks>
    /// 跨帳號的檢視與目前的檢視也不接受拖放，但那兩者看的是拖曳的來源與目標的關係，不在這裡判斷。
    /// </remarks>
    public static MailActionKind? DropAction(CollectionFacts destination, bool usesLabels)
    {
        ArgumentNullException.ThrowIfNull(destination);

        return destination.Role switch
        {
            FolderRole.Sent or FolderRole.Drafts => null,
            FolderRole.Trash => MailActionKind.Delete,
            FolderRole.Junk => MailActionKind.MarkJunk,
            FolderRole.Inbox => usesLabels ? MailActionKind.MoveToLabel : MailActionKind.MoveToFolder,
            FolderRole.Archive => MailActionKind.MoveToFolder,
            _ => destination.IsLabel ? MailActionKind.MoveToLabel : MailActionKind.MoveToFolder,
        };
    }

    /// <summary>會讓郵件離開目前位置的動作；草稿不隨討論串移動，所以草稿的檢視中它們沒有作用對象。</summary>
    private static bool MovesMessages(MailActionKind kind) => kind is MailActionKind.Archive
        or MailActionKind.Delete or MailActionKind.MarkJunk or MailActionKind.MarkNotJunk
        or MailActionKind.MoveToFolder or MailActionKind.MoveToLabel
        or MailActionKind.RemoveFromView or MailActionKind.DropOn;

    private static bool NeedsServer(MailActionKind kind, MailViewPlacement? placement) =>
        kind is MailActionKind.Archive or MailActionKind.MarkJunk or MailActionKind.MarkNotJunk
            or MailActionKind.MoveToLabel or MailActionKind.AddLabel or MailActionKind.RemoveLabel
        || (kind == MailActionKind.RemoveFromView && placement != MailViewPlacement.Starred);

    private static bool NeedsLabels(MailActionKind kind) =>
        kind is MailActionKind.MoveToLabel or MailActionKind.AddLabel or MailActionKind.RemoveLabel;

    private static bool NeedsOneAccount(MailActionKind kind) => kind is MailActionKind.MoveToFolder
        or MailActionKind.MoveToLabel or MailActionKind.AddLabel or MailActionKind.RemoveLabel;
}
