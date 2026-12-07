using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Operations;

/// <summary>帳號中的一個資料夾或標籤。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="Role">
/// 用途。使用標籤的帳號中，所有郵件是角色為封存、不是標籤的資料夾；收件匣、寄件備份、草稿是有角色的標籤。
/// </param>
/// <param name="IsLabel">是標籤而不是資料夾。</param>
public sealed record CollectionFacts(FolderId Id, FolderRole Role, bool IsLabel);

/// <summary>策略需要的帳號事實。</summary>
public sealed record AccountFacts
{
    /// <param name="id">帳號。</param>
    /// <param name="usesLabels">帳號使用標籤（Gmail）。</param>
    /// <param name="canOperate">帳號啟用而且不是範例資料；離線或需要重新授權的帳號仍然可以操作。</param>
    /// <param name="collections">帳號的資料夾與標籤；不含星號與所有郵件兩個檢視集合。</param>
    /// <exception cref="ArgumentException">同一個識別碼出現兩次，或一般以外的角色出現在兩個集合。</exception>
    public AccountFacts(AccountId id, bool usesLabels, bool canOperate, IReadOnlyList<CollectionFacts> collections)
    {
        ArgumentNullException.ThrowIfNull(collections);
        if (collections.Select(c => c.Id).Distinct().Count() != collections.Count)
        {
            throw new ArgumentException("Each collection appears once.", nameof(collections));
        }

        if (collections.Where(c => c.Role != FolderRole.General).GroupBy(c => c.Role).Any(g => g.Count() > 1))
        {
            throw new ArgumentException("Within an account each role other than general belongs to one collection at most.", nameof(collections));
        }

        Id = id;
        UsesLabels = usesLabels;
        CanOperate = canOperate;
        Collections = collections;
    }

    public AccountId Id { get; }

    public bool UsesLabels { get; }

    public bool CanOperate { get; }

    public IReadOnlyList<CollectionFacts> Collections { get; }

    /// <summary>
    /// 帳號是本機封存：操作只改本機資料並立即完成，刪除一律是永久刪除，不提供需要伺服器角色的動作。
    /// </summary>
    public bool IsLocalArchive { get; init; }

    /// <summary>識別碼對應的集合；不屬於這個帳號時為 <see langword="null"/>。</summary>
    public CollectionFacts? Find(FolderId id) => Collections.FirstOrDefault(c => c.Id == id);

    /// <summary>持有這個角色的集合；沒有時為 <see langword="null"/>。一般角色沒有唯一的集合，傳回 <see langword="null"/>。</summary>
    public CollectionFacts? WithRole(FolderRole role) =>
        role == FolderRole.General ? null : Collections.FirstOrDefault(c => c.Role == role);
}

/// <summary>郵件的一份有效副本（投影後）。</summary>
public sealed record CopyFacts
{
    /// <param name="copy">副本：已確認的副本，或日誌中的搬移產生的待定副本。</param>
    /// <param name="folder">副本所在的資料夾；待定副本是產生它的搬移的目的地。</param>
    /// <param name="seen">已讀。</param>
    /// <param name="flagged">星號。</param>
    /// <exception cref="ArgumentException">副本是計畫中的副本，或已確認副本的資料夾與 <paramref name="folder"/> 不同。</exception>
    public CopyFacts(CopyRef copy, FolderId folder, bool seen, bool flagged)
    {
        ArgumentNullException.ThrowIfNull(copy);
        if (copy is PlannedCopy || (copy is ConfirmedCopy confirmed && confirmed.Folder != folder))
        {
            throw new ArgumentException("A copy is a confirmed copy in its folder or a pending copy.", nameof(copy));
        }

        Copy = copy;
        Folder = folder;
        Seen = seen;
        Flagged = flagged;
    }

    public CopyRef Copy { get; }

    public FolderId Folder { get; }

    public bool Seen { get; }

    public bool Flagged { get; }

    /// <summary>已回覆（<c>\Answered</c>）。</summary>
    public bool Answered { get; init; }

    /// <summary>已轉寄（<c>$Forwarded</c>）。</summary>
    public bool Forwarded { get; init; }
}

/// <summary>討論串中的一封郵件（投影後）。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="Received">收信時間。</param>
/// <param name="IsDraft">是草稿。</param>
/// <param name="Copies">有效副本。</param>
/// <param name="Labels">有效標籤（使用標籤的帳號）。</param>
public sealed record MessageFacts(MessageId Id, DateTimeOffset Received, bool IsDraft, IReadOnlyList<CopyFacts> Copies, IReadOnlyList<FolderId> Labels);

/// <summary>作用對象中的一個討論串與它所有存在的郵件，包含只在垃圾郵件或垃圾桶中的。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="Account">所屬帳號。</param>
/// <param name="Messages">郵件。</param>
public sealed record ThreadFacts(ThreadId Id, AccountId Account, IReadOnlyList<MessageFacts> Messages);
