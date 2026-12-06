namespace MailDesk.Core.Mailbox;

/// <summary>一個電子郵件位址與它的顯示名稱。</summary>
/// <param name="DisplayName">顯示名稱；郵件沒有提供時為 <see langword="null"/>。</param>
/// <param name="Address">電子郵件位址。</param>
public sealed record EmailAddress(string? DisplayName, string Address);

/// <summary>
/// 清單中一個討論串要顯示的資訊。最後時間與未讀依檢視而定，只計算屬於檢視範圍（資料夾、標籤或跨帳號的集合）的郵件，
/// 所以同一個檢視中粗體的列數、未讀篩選的結果與未讀計數一致；其餘欄位是整個討論串的值。
/// </summary>
/// <param name="Id">識別碼。</param>
/// <param name="Account">所屬帳號。</param>
/// <param name="Senders">
/// 討論串中除了帳號本身以外的寄件者，依第一次出現的順序排列、不重複。
/// 是空的表示所有郵件都是帳號本身寄出的。
/// </param>
/// <param name="Recipients">
/// 帳號本身寄出之郵件的收件者（不含帳號本身），依第一次出現的順序排列、不重複；
/// 用在沒有其他寄件者的討論串。
/// </param>
/// <param name="Subject">主旨；郵件沒有主旨時是空字串。</param>
/// <param name="Snippet">最後一封郵件內文的開頭；內文尚未下載時為 <see langword="null"/>。</param>
/// <param name="LastActivity">
/// 檢視範圍內最後一封郵件的收信時間；清單依它由新到舊排列。兩個例外：收件匣與統一收件匣中已喚回、使用者還沒開啟的討論串
/// 是喚回時刻與最後一封郵件的時間中較晚的一個；「稍後處理」檢視中是喚回時間（清單依它由近到遠排列）。
/// </param>
/// <param name="MessageCount">郵件數，至少為 1。</param>
/// <param name="IsUnread">檢視範圍內有任何一封未讀的郵件。</param>
/// <param name="IsStarred">有任何一封加上星號的郵件。</param>
/// <param name="HasAttachments">有任何一封郵件帶有附件。</param>
/// <param name="HasDraft">含有尚未寄出的草稿。</param>
/// <param name="IsPendingSync">有尚未送達伺服器的本機變更。</param>
/// <param name="NeedsAttention">有需要使用者處理才能解決的問題。</param>
public sealed record ThreadSummary(
    ThreadId Id,
    AccountId Account,
    IReadOnlyList<EmailAddress> Senders,
    IReadOnlyList<EmailAddress> Recipients,
    string Subject,
    string? Snippet,
    DateTimeOffset LastActivity,
    int MessageCount,
    bool IsUnread,
    bool IsStarred,
    bool HasAttachments,
    bool HasDraft,
    bool IsPendingSync,
    bool NeedsAttention)
{
    /// <summary>含有編輯中的衝突副本（其他用戶端修改了同一份草稿時保留下來的另一個版本）；清單列標示「衝突的版本」。</summary>
    public bool HasConflictDraft { get; init; }

    /// <summary>
    /// 討論串稍後處理中時的喚回時間；不在稍後處理中時為 <see langword="null"/>。清單列（例如搜尋結果與所有郵件）以圖示標示。
    /// </summary>
    public DateTimeOffset? SnoozedUntil { get; init; }
}

/// <summary>討論串離開清單的原因。</summary>
public enum RemovalReason
{
    /// <summary>使用者在這個應用程式執行的操作，例如封存、刪除、搬移。</summary>
    LocalAction,

    /// <summary>同步、其他用戶端或規則造成的變動。</summary>
    OtherSource,
}

/// <summary>一個離開清單的討論串與原因。</summary>
public readonly record struct ThreadRemoval(ThreadId Thread, RemovalReason Reason);

/// <summary>「載入更多」的結果：接在目前已載入範圍之後的討論串。</summary>
/// <param name="Generation">產生這個結果的查詢的世代編號。</param>
/// <param name="Items">新載入的討論串，依清單順序排列，接在已載入的範圍之後。</param>
/// <param name="HasMore">已載入的範圍之後還有討論串。</param>
public sealed record ThreadListPage(long Generation, IReadOnlyList<ThreadSummary> Items, bool HasMore);

/// <summary>已載入範圍內的一次變動。</summary>
/// <param name="Generation">產生這個變動的查詢的世代編號。</param>
/// <param name="Order">變動之後已載入範圍的完整順序；順序改變以它表達。</param>
/// <param name="Added">新進入已載入範圍的討論串。</param>
/// <param name="Updated">內容改變的討論串。</param>
/// <param name="Removed">離開已載入範圍的討論串與原因。</param>
/// <param name="HasMore">已載入的範圍之後還有討論串。</param>
public sealed record ThreadListChange(
    long Generation,
    IReadOnlyList<ThreadId> Order,
    IReadOnlyList<ThreadSummary> Added,
    IReadOnlyList<ThreadSummary> Updated,
    IReadOnlyList<ThreadRemoval> Removed,
    bool HasMore);

/// <summary>依檢視描述開啟討論串清單的即時查詢。</summary>
public interface IThreadListSource
{
    /// <summary>
    /// 開啟一個檢視的即時查詢。每次開啟都得到新的、較大的世代編號，
    /// 呼叫端以它丟棄檢視描述改變之前才送達的結果。開啟本身不讀取資料。
    /// </summary>
    IThreadListQuery Open(MailboxView view);
}

/// <summary>
/// 一個檢視的即時查詢。清單依最後一封郵件的時間由新到舊排列，時間相同時依識別碼由大到小；
/// 已載入的範圍以最後載入之項目的排序鍵為界（鍵集分頁），不以位移或頁碼表示。
/// </summary>
/// <remarks>
/// 載入的結果與變動通知都屬於同一個世代，並且依發生的順序送達：
/// 呼叫端依序套用就能得到與資料一致的已載入範圍。
/// </remarks>
public interface IThreadListQuery : IDisposable
{
    MailboxView View { get; }

    /// <summary>世代編號；同一個來源開啟的查詢，越晚開啟的編號越大。</summary>
    long Generation { get; }

    /// <summary>
    /// 把已載入的範圍向後延伸最多 <paramref name="count"/> 個討論串。第一次呼叫載入清單的開頭。
    /// </summary>
    ValueTask<ThreadListPage> LoadMoreAsync(int count, CancellationToken cancellationToken);

    /// <summary>
    /// 已載入範圍內有討論串新增、更新、移除或順序改變時引發；尚未載入任何項目之前不會引發。
    /// 可能在任何執行緒上引發；查詢釋放之後不再引發。
    /// </summary>
    event EventHandler<ThreadListChange>? Changed;
}
