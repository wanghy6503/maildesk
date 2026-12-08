using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Contacts;

/// <summary>通訊錄的穩定識別碼。</summary>
public readonly record struct AddressBookId(long Value)
{
    /// <summary>「這台電腦」通訊錄：恰好一本，識別碼固定是 1，不能刪除，也不同步。</summary>
    public static AddressBookId ThisComputer { get; } = new(1);

    /// <summary>是「這台電腦」通訊錄。</summary>
    public bool IsThisComputer => Value == ThisComputer.Value;
}

/// <summary>通訊錄的來源。</summary>
public enum AddressBookSource
{
    /// <summary>這台電腦：只存在本機。</summary>
    ThisComputer,

    /// <summary>帳號的 CardDAV 服務中的一個通訊錄集合。</summary>
    CardDav,

    /// <summary>Google 帳號的「我的聯絡人」。</summary>
    Google,

    /// <summary>Microsoft 帳號的一個聯絡人資料夾。</summary>
    Microsoft,
}

/// <summary>通訊錄中群組的形式。</summary>
public enum ContactGroupForm
{
    /// <summary>沒有群組。</summary>
    None,

    /// <summary>只存在本機的群組（「這台電腦」）。</summary>
    Local,

    /// <summary>vCard 4 的群組卡片（<c>KIND:group</c> 與 <c>MEMBER</c>）。</summary>
    VCardKind,

    /// <summary>Apple 的群組卡片（<c>X-ADDRESSBOOKSERVER-KIND:group</c> 與 <c>X-ADDRESSBOOKSERVER-MEMBER</c>）。</summary>
    AddressBookServer,

    /// <summary>供應者原生的群組（例如 Google 的聯絡人群組）。</summary>
    Native,
}

/// <summary>一個欄位的數量上限。</summary>
/// <param name="Field">欄位（只用一個旗標）。</param>
/// <param name="Maximum">最多幾個值。</param>
public sealed record ContactFieldLimit(ContactCardFields Field, int Maximum)
{
    /// <summary>
    /// 只限制某一種類時是那個種類的列舉成員名稱（例如電話的 <c>Mobile</c>、地址的 <c>Work</c>）；限制整個欄位時為 <see langword="null"/>。
    /// </summary>
    public string? Kind { get; init; }
}

/// <summary>
/// 一本通訊錄的能力描述：供應者之間的差異都在這裡，介面與用例依它決定可以做的事，不判斷供應者。
/// 同步的通訊錄由供應者在每次同步時決定，保存在通訊錄的紀錄中。
/// </summary>
public sealed record AddressBookCapabilities
{
    /// <summary>「這台電腦」的能力：可以寫入、本機的群組、沒有上限。</summary>
    public static AddressBookCapabilities ThisComputer { get; } = new() { CanWrite = true, Groups = ContactGroupForm.Local };

    /// <summary>可以寫入；伺服器回報唯讀、或沒有寫入的權限時為否。</summary>
    public bool CanWrite { get; init; } = true;

    /// <summary>群組的形式。</summary>
    public ContactGroupForm Groups { get; init; }

    /// <summary>各欄位（或某一種類）的數量上限；沒有上限的欄位不列出。</summary>
    public IReadOnlyList<ContactFieldLimit> Limits { get; init; } = [];

    /// <summary>不支援的欄位：編輯時不提供，同步下來的不會有值。</summary>
    public ContactCardFields Unsupported { get; init; }

    /// <summary>新卡片的 vCard 版本（<c>3.0</c> 或 <c>4.0</c>）；不以 vCard 保存的來源為 <see langword="null"/>。</summary>
    public string? NewCardVersion { get; init; }

    /// <summary>支援增量同步（同步報告或供應者的同步權杖）。</summary>
    public bool IncrementalSync { get; init; }

    public bool Equals(AddressBookCapabilities? other) =>
        other is not null
        && CanWrite == other.CanWrite
        && Groups == other.Groups
        && Limits.SequenceEqual(other.Limits)
        && Unsupported == other.Unsupported
        && NewCardVersion == other.NewCardVersion
        && IncrementalSync == other.IncrementalSync;

    public override int GetHashCode() => HashCode.Combine(CanWrite, Groups, Limits.Count, Unsupported, NewCardVersion, IncrementalSync);
}

/// <summary>通訊錄為什麼不能寫入。</summary>
public enum AddressBookReadOnlyReason
{
    /// <summary>可以寫入。</summary>
    None,

    /// <summary>伺服器回報這本通訊錄是唯讀的（或沒有寫入的權限）。</summary>
    ServerReadOnly,

    /// <summary>帳號已停用：資料保留、唯讀顯示，不同步。</summary>
    AccountDisabled,
}

/// <summary>一本通訊錄。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="Account">同步它的帳號；「這台電腦」為 <see langword="null"/>。</param>
/// <param name="Source">來源。</param>
/// <param name="Name">伺服器提供的名稱（沒有時是網址的最後一段）；「這台電腦」是空字串，介面依語言顯示名稱。</param>
/// <param name="Description">說明；可以是空的。</param>
/// <param name="Capabilities">能力描述。</param>
/// <param name="LastSyncedAt">最近一次同步完成的時間；從未完成或「這台電腦」為 <see langword="null"/>。</param>
public sealed record AddressBook(
    AddressBookId Id,
    AccountId? Account,
    AddressBookSource Source,
    string Name,
    string Description,
    AddressBookCapabilities Capabilities,
    DateTimeOffset? LastSyncedAt)
{
    /// <summary>不能寫入的原因；可以寫入時是 <see cref="AddressBookReadOnlyReason.None"/>。</summary>
    public AddressBookReadOnlyReason ReadOnly { get; init; }

    /// <summary>不能寫入：沒有新增、編輯、刪除、群組與合併的入口。</summary>
    public bool IsReadOnly => ReadOnly != AddressBookReadOnlyReason.None;
}

/// <summary>群組的穩定識別碼。</summary>
public readonly record struct ContactGroupId(long Value);

/// <summary>一個群組。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="AddressBook">所屬的通訊錄。</param>
/// <param name="Name">名稱。</param>
/// <param name="MemberCount">顯示的成員數。</param>
public sealed record ContactGroup(ContactGroupId Id, AddressBookId AddressBook, string Name, int MemberCount)
{
    /// <summary>有還沒送到伺服器的變更。</summary>
    public bool HasPendingChanges { get; init; }
}

/// <summary>聯絡人為什麼不能修改。</summary>
public enum ContactReadOnlyReason
{
    /// <summary>可以修改。</summary>
    None,

    /// <summary>通訊錄是唯讀的（伺服器回報唯讀，或帳號已停用；見通訊錄的 <see cref="AddressBook.ReadOnly"/>）。</summary>
    AddressBookReadOnly,

    /// <summary>原文無法解讀（或太大）：只顯示名稱，可以刪除。</summary>
    Unreadable,

    /// <summary>原文是 vCard 2.1：可以讀取但不寫回，可以刪除。</summary>
    UnsupportedVersion,
}

/// <summary>通訊錄中的一位聯絡人。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="AddressBook">所屬的通訊錄。</param>
/// <param name="Card">顯示的欄位：同步的聯絡人是伺服器最後確認的原文加上還沒送出的變更。</param>
/// <param name="CreatedAt">在這台電腦建立的時間。</param>
/// <param name="ModifiedAt">在這台電腦最後修改的時間。</param>
public sealed record ContactEntry(ContactId Id, AddressBookId AddressBook, ContactCard Card, DateTimeOffset CreatedAt, DateTimeOffset ModifiedAt)
{
    /// <summary>有還沒送到伺服器的變更（介面顯示「尚未同步」）。</summary>
    public bool HasPendingChanges { get; init; }

    /// <summary>不能修改的原因。</summary>
    public ContactReadOnlyReason ReadOnly { get; init; }

    /// <summary>所屬的群組（同一本通訊錄中），依識別碼。</summary>
    public IReadOnlyList<ContactGroupId> Groups { get; init; } = [];

    /// <summary>主要的位址；沒有位址時是空字串。</summary>
    public string PrimaryAddress => Card.Emails.Count > 0 ? Card.Emails[0].Address : string.Empty;
}

/// <summary>聯絡人清單的條件。</summary>
public sealed record ContactQuery
{
    /// <summary>所有通訊錄的聯絡人（不合併同一個人，以通訊錄區分）。</summary>
    public static ContactQuery All { get; } = new();

    /// <summary>只列這本通訊錄；<see langword="null"/> 時列出所有通訊錄。</summary>
    public AddressBookId? AddressBook { get; init; }

    /// <summary>只列這個群組的成員；<see langword="null"/> 時不限。</summary>
    public ContactGroupId? Group { get; init; }

    /// <summary>
    /// 搜尋文字：名稱、位址、電話或公司的子字串（先以 NFKC 正規化、不分大小寫）；空白時不篩選。
    /// </summary>
    public string Search { get; init; } = string.Empty;
}

/// <summary>聯絡人的往來：每個帳號與每個位址的往來次數，以及近期往來的討論串（與 <see cref="ContactDetails"/> 的定義相同）。</summary>
/// <param name="Interactions">往來紀錄，依帳號的順序、再依位址。</param>
/// <param name="RecentThreads">近期往來的討論串，依最後時間由新到舊，最多 <see cref="ContactDetails.RecentThreadLimit"/> 個。</param>
public sealed record ContactActivity(IReadOnlyList<ContactInteraction> Interactions, IReadOnlyList<ThreadSummary> RecentThreads);

/// <summary>寫入被拒絕的原因。</summary>
public enum ContactWriteRejection
{
    /// <summary>通訊錄是唯讀的（伺服器回報唯讀）。</summary>
    AddressBookReadOnly,

    /// <summary>帳號已停用：資料唯讀。</summary>
    AccountDisabled,

    /// <summary>聯絡人無法解讀或是 vCard 2.1：只能刪除。</summary>
    ContactReadOnly,

    /// <summary>通訊錄沒有群組（能力描述的群組形式是沒有）。</summary>
    GroupsNotSupported,

    /// <summary>同一本通訊錄中已有同名的群組（不分大小寫）。</summary>
    GroupNameInUse,

    /// <summary>群組的名稱是空的。</summary>
    GroupNameEmpty,

    /// <summary>聯絡人與群組（或要合併的聯絡人）不在同一本通訊錄。</summary>
    DifferentAddressBook,
}

/// <summary>寫入被拒絕；沒有寫入任何東西。</summary>
public sealed class ContactWriteException : InvalidOperationException
{
    public ContactWriteException()
        : this(ContactWriteRejection.AddressBookReadOnly)
    {
    }

    public ContactWriteException(string message)
        : base(message)
    {
    }

    public ContactWriteException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ContactWriteException(ContactWriteRejection reason)
        : base("The contact change was rejected: " + reason)
    {
        Reason = reason;
    }

    /// <summary>原因。</summary>
    public ContactWriteRejection Reason { get; }
}

/// <summary>
/// 多個通訊錄的聯絡人：清單、詳情、新增、修改、刪除、群組、合併重複、匯入匯出與複製到「這台電腦」。
/// 所有方法都可以從任何執行緒呼叫；寫入完成之後才傳回。
/// </summary>
/// <remarks>
/// <para>
/// 「這台電腦」直接寫入：一個電子郵件位址只屬於一位聯絡人，至少要有一個合法的位址（<see cref="ContactValidation"/>）。
/// 同步的通訊錄在一個交易中更新本機的顯示並記下一筆待送出的變更（意圖），同步時依建立的順序送到伺服器；
/// 同一位聯絡人還沒送出的變更合併（修改＋修改＝一筆修改、新增＋修改＝新增、新增＋刪除＝兩者都不送、修改＋刪除＝刪除）。
/// 唯讀的通訊錄、停用的帳號、無法解讀與 vCard 2.1 的聯絡人拒絕修改（<see cref="ContactWriteException"/>）。
/// </para>
/// <para>
/// 聯絡人的寫入不經過郵件的操作日誌，也沒有復原；刪除由介面先確認。
/// </para>
/// </remarks>
public interface IAddressBookContacts
{
    /// <summary>任何通訊錄、聯絡人或群組改變之後引發（本機的寫入與同步），在完成寫入的執行緒上；介面要自行轉到介面執行緒。</summary>
    event EventHandler? Changed;

    /// <summary>通訊錄：「這台電腦」第一，其餘依帳號的排列、同一個帳號內依名稱。</summary>
    Task<IReadOnlyList<AddressBook>> ListAddressBooksAsync(CancellationToken cancellationToken = default);

    /// <summary>群組，依通訊錄的排列、再依名稱；<paramref name="addressBook"/> 指定時只列那一本的。等待刪除的群組不列出。</summary>
    Task<IReadOnlyList<ContactGroup>> ListGroupsAsync(AddressBookId? addressBook, CancellationToken cancellationToken = default);

    /// <summary>聯絡人清單，依顯示的名稱（顯示名稱，沒有時是主要的位址）排序。等待刪除的聯絡人不列出。</summary>
    Task<IReadOnlyList<ContactEntry>> ListContactsAsync(ContactQuery query, CancellationToken cancellationToken = default);

    /// <summary>一位聯絡人；不存在或等待刪除時為 <see langword="null"/>。</summary>
    Task<ContactEntry?> GetContactAsync(ContactId contact, CancellationToken cancellationToken = default);

    /// <summary>位址的往來紀錄與近期往來的討論串（所有帳號，只查本機）。</summary>
    Task<ContactActivity> GetActivityAsync(IReadOnlyList<string> addresses, CancellationToken cancellationToken = default);

    /// <summary>在通訊錄中新增一位聯絡人；欄位以 <see cref="ContactCard.Normalize"/> 的形式保存。</summary>
    /// <exception cref="ContactValidationException">「這台電腦」的欄位不能保存（沒有合法的位址、位址重複或已屬於另一位聯絡人）。</exception>
    /// <exception cref="ContactWriteException">通訊錄不能寫入。</exception>
    /// <exception cref="KeyNotFoundException">通訊錄不存在。</exception>
    Task<ContactEntry> CreateContactAsync(AddressBookId addressBook, ContactCard card, CancellationToken cancellationToken = default);

    /// <summary>以新的欄位取代聯絡人顯示的欄位；同步的通訊錄只記下改變的欄位。</summary>
    /// <exception cref="ContactValidationException">「這台電腦」的欄位不能保存。</exception>
    /// <exception cref="ContactWriteException">通訊錄或聯絡人不能修改。</exception>
    /// <exception cref="KeyNotFoundException">聯絡人不存在。</exception>
    Task<ContactEntry> UpdateContactAsync(ContactId contact, ContactCard card, CancellationToken cancellationToken = default);

    /// <summary>刪除聯絡人（同步的通訊錄會刪除伺服器上的資源）。無法解讀與 vCard 2.1 的聯絡人也可以刪除。</summary>
    /// <returns>找到並刪除了；不存在時為 <see langword="false"/>。</returns>
    /// <exception cref="ContactWriteException">通訊錄不能寫入。</exception>
    Task<bool> DeleteContactAsync(ContactId contact, CancellationToken cancellationToken = default);

    /// <summary>新增群組；名稱去掉前後空白後不能是空的，也不能與同一本通訊錄的群組同名（不分大小寫）。</summary>
    /// <exception cref="ContactWriteException">通訊錄不能寫入、沒有群組、名稱是空的或已被使用。</exception>
    /// <exception cref="KeyNotFoundException">通訊錄不存在。</exception>
    Task<ContactGroup> CreateGroupAsync(AddressBookId addressBook, string name, CancellationToken cancellationToken = default);

    /// <summary>群組改名；規則同 <see cref="CreateGroupAsync"/>。</summary>
    /// <exception cref="ContactWriteException">通訊錄不能寫入、名稱是空的或已被使用。</exception>
    /// <exception cref="KeyNotFoundException">群組不存在。</exception>
    Task<ContactGroup> RenameGroupAsync(ContactGroupId group, string name, CancellationToken cancellationToken = default);

    /// <summary>刪除群組；成員不刪除。</summary>
    /// <returns>找到並刪除了；不存在時為 <see langword="false"/>。</returns>
    /// <exception cref="ContactWriteException">通訊錄不能寫入。</exception>
    Task<bool> DeleteGroupAsync(ContactGroupId group, CancellationToken cancellationToken = default);

    /// <summary>把聯絡人加入群組；已是成員的略過。聯絡人必須在群組的通訊錄中。</summary>
    /// <exception cref="ContactWriteException">通訊錄不能寫入，或聯絡人不在同一本通訊錄。</exception>
    /// <exception cref="KeyNotFoundException">群組或聯絡人不存在。</exception>
    Task AddToGroupAsync(ContactGroupId group, IReadOnlyCollection<ContactId> contacts, CancellationToken cancellationToken = default);

    /// <summary>把聯絡人移出群組；不是成員的略過。</summary>
    /// <exception cref="ContactWriteException">通訊錄不能寫入。</exception>
    /// <exception cref="KeyNotFoundException">群組不存在。</exception>
    Task RemoveFromGroupAsync(ContactGroupId group, IReadOnlyCollection<ContactId> contacts, CancellationToken cancellationToken = default);

    /// <summary>
    /// 可能重複的聯絡人：同一本通訊錄中有相同的電子郵件位址（不分大小寫）或相同的電話（只比較數字）的聯絡人，
    /// 以關聯連成組（A 與 B 同位址、B 與 C 同電話時三人一組），每組依識別碼排列；無法解讀與 vCard 2.1 的聯絡人不列入。
    /// </summary>
    Task<IReadOnlyList<IReadOnlyList<ContactId>>> FindDuplicatesAsync(AddressBookId addressBook, CancellationToken cancellationToken = default);

    /// <summary>
    /// 合併重複：保留 <paramref name="keep"/>，欄位取聯集（單值的欄位保留它的值，空白時依序取其他人的；清單合併並去掉重複），
    /// 其他人刪除。同步的通訊錄是一筆修改加上數筆刪除的意圖。全部在一個交易中。
    /// </summary>
    /// <exception cref="ContactWriteException">通訊錄不能寫入、聯絡人不能修改，或不在同一本通訊錄。</exception>
    /// <exception cref="KeyNotFoundException">任何一位聯絡人不存在。</exception>
    Task<ContactEntry> MergeContactsAsync(ContactId keep, IReadOnlyCollection<ContactId> others, CancellationToken cancellationToken = default);

    /// <summary>
    /// 匯入 vCard 到一本可寫入的通訊錄。「這台電腦」依手動聯絡人的匯入規則（基本欄位、以位址合併到既有的聯絡人、沒有合法位址的卡片略過）；
    /// 同步的通訊錄讀取完整的欄位，以位址比對同一本中的聯絡人並合併（只補空白的欄位與新的值），其他的新增；每一位是一筆意圖。
    /// 全部在一個交易中寫入。
    /// </summary>
    /// <exception cref="ContactWriteException">通訊錄不能寫入。</exception>
    /// <exception cref="KeyNotFoundException">通訊錄不存在。</exception>
    Task<ContactImportResult> ImportAsync(AddressBookId addressBook, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default);

    /// <summary>
    /// 匯出聯絡人：同步的 vCard 聯絡人匯出伺服器的原文，其他來源與「這台電腦」產生 vCard 3.0；依清單的順序，UTF-8、CRLF。
    /// </summary>
    /// <param name="contacts">要匯出的聯絡人；已不存在的略過。</param>
    /// <param name="cancellationToken">取消。</param>
    Task<ContactExport> ExportAsync(IReadOnlyCollection<ContactId> contacts, CancellationToken cancellationToken = default);

    /// <summary>匯出一本通訊錄的所有聯絡人；<paramref name="addressBook"/> 為 <see langword="null"/> 時匯出所有通訊錄。規則同 <see cref="ExportAsync(IReadOnlyCollection{ContactId}, CancellationToken)"/>。</summary>
    Task<ContactExport> ExportAsync(AddressBookId? addressBook, CancellationToken cancellationToken = default);

    /// <summary>
    /// 把聯絡人複製到「這台電腦」：新增一位手動聯絡人；它的位址已屬於「這台電腦」的另一位聯絡人時改為合併到那一位（只補空白的欄位與新的值）。
    /// 唯讀的通訊錄也可以複製。
    /// </summary>
    /// <returns>新增或合併的那一位。</returns>
    /// <exception cref="ContactValidationException">聯絡人沒有合法的電子郵件位址（「這台電腦」的聯絡人至少要有一個）。</exception>
    /// <exception cref="KeyNotFoundException">聯絡人不存在。</exception>
    Task<ContactEntry> CopyToThisComputerAsync(ContactId contact, CancellationToken cancellationToken = default);
}

/// <summary>收件者欄位的一個群組候選。</summary>
/// <param name="Id">群組。</param>
/// <param name="AddressBook">所屬的通訊錄。</param>
/// <param name="Name">名稱。</param>
/// <param name="MemberCount">成員數。</param>
public sealed record ContactGroupSuggestion(ContactGroupId Id, AddressBookId AddressBook, string Name, int MemberCount);

/// <summary>群組展開成的一個收件者。</summary>
/// <param name="Address">成員的主要位址（使用者輸入的形式）。</param>
/// <param name="DisplayName">成員的名稱；沒有時為 <see langword="null"/>。</param>
public sealed record ContactGroupRecipient(string Address, string? DisplayName);

/// <summary>收件者欄位的群組：以名稱的開頭找群組，選擇時展開為成員的主要位址。</summary>
public interface IContactGroupDirectory
{
    /// <summary>
    /// 名稱的開頭符合 <paramref name="query"/>（去掉前後空白、不分大小寫、先以 NFKC 正規化）的群組，依通訊錄的排列、再依名稱，最多 <paramref name="limit"/> 個。
    /// <paramref name="query"/> 是空白時沒有候選。等待刪除的群組不列出。
    /// </summary>
    Task<IReadOnlyList<ContactGroupSuggestion>> FindGroupsAsync(string query, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// 群組的成員展開為每位成員的主要位址，依成員的顯示名稱排列；沒有位址的成員略過，重複的位址（不分大小寫）只出現一次。
    /// 群組不存在時是空的。
    /// </summary>
    Task<IReadOnlyList<ContactGroupRecipient>> ExpandGroupAsync(ContactGroupId group, CancellationToken cancellationToken = default);
}
