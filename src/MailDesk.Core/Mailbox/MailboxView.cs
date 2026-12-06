namespace MailDesk.Core.Mailbox;

/// <summary>清單顯示的內容種類。</summary>
public enum MailboxViewKind
{
    UnifiedInbox,
    Folder,
    Label,
    Starred,
    Drafts,
    Sent,
    AllMail,

    /// <summary>
    /// 稍後處理中的討論串（跨帳號或單一帳號），依喚回時間由近到遠排列；清單列的時間是喚回時間。
    /// 不是集合：搜尋以它為範圍時改為所有郵件。
    /// </summary>
    Snoozed,

    /// <summary>
    /// 有等待中或已觸發的未回覆提醒的討論串（跨帳號或單一帳號），依期限由早到晚排列；已觸發的期限都已過去，因此排在最上方。
    /// 清單列的時間是期限。不是集合：搜尋以它為範圍時改為所有郵件。
    /// </summary>
    Reminders,
}

/// <summary>清單的篩選條件。</summary>
public enum ThreadFilter
{
    All,
    Unread,
    Starred,
    HasAttachments,
}

/// <summary>
/// 決定清單顯示哪些討論串的檢視描述。所有欄位都相同時是同一個檢視（值相等），
/// 因此可以直接作為「每個檢視各自保存的狀態」的索引鍵。
/// </summary>
/// <remarks>
/// 種類、帳號範圍與資料夾在建立時決定且不能以 <c>with</c> 改變，確保資料夾與標籤一定屬於某個帳號、
/// 其他種類一定沒有資料夾；篩選與搜尋文字可以用 <c>with</c> 產生同一位置的另一個檢視。
/// </remarks>
public sealed record MailboxView
{
    private readonly string _searchText = string.Empty;

    /// <param name="kind">內容種類。</param>
    /// <param name="account">帳號範圍；<see langword="null"/> 表示全部帳號。資料夾與標籤必須指定。</param>
    /// <param name="folder">資料夾或標籤；只有種類為資料夾或標籤時指定。</param>
    public MailboxView(MailboxViewKind kind, AccountId? account = null, FolderId? folder = null)
    {
        bool needsFolder = kind is MailboxViewKind.Folder or MailboxViewKind.Label;
        if (needsFolder && (account is null || folder is null))
        {
            throw new ArgumentException("A folder or label view needs both an account and a folder.", nameof(folder));
        }

        if (!needsFolder && folder is not null)
        {
            throw new ArgumentException($"A {kind} view cannot name a folder.", nameof(folder));
        }

        Kind = kind;
        Account = account;
        Folder = folder;
    }

    public MailboxViewKind Kind { get; }

    /// <summary>帳號範圍；<see langword="null"/> 表示全部帳號。</summary>
    public AccountId? Account { get; }

    /// <summary>種類為資料夾或標籤時的識別碼。</summary>
    public FolderId? Folder { get; }

    public ThreadFilter Filter { get; init; }

    /// <summary>
    /// 搜尋文字；空字串表示不是搜尋結果。前後的空白會被去掉，
    /// 只差在前後空白的兩次搜尋得到同樣的結果，應該是同一個檢視。
    /// </summary>
    public string SearchText
    {
        get => _searchText;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _searchText = value.Trim();
        }
    }

    public bool IsSearch => SearchText.Length > 0;

    /// <summary>
    /// 搜尋也包含垃圾桶與垃圾郵件（「也搜尋垃圾桶與垃圾郵件」）：範圍加上帳號範圍內的垃圾桶與垃圾郵件，
    /// 只在它們之中有副本的郵件也參與。為否時，範圍不是它們、查詢也沒有指向它們的 <c>in:</c> 時排除這些郵件。
    /// 只對搜尋的檢視有意義。
    /// </summary>
    public bool SearchIncludesTrashAndSpam { get; init; }
}
