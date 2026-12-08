using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Contacts;

/// <summary>手動建立的聯絡人的穩定識別碼。</summary>
public readonly record struct ContactId(long Value);

/// <summary>
/// 聯絡人清單中一個項目的識別：手動的聯絡人以識別碼，往來擷取的項目以位址（轉為小寫）。
/// 清單的選取與匯出的選取都以它指稱項目，不以列的位置指稱。
/// </summary>
public readonly record struct ContactKey
{
    private ContactKey(ContactId? contact, string? address)
    {
        Contact = contact;
        Address = address;
    }

    /// <summary>手動聯絡人的識別碼；往來擷取的項目為 <see langword="null"/>。</summary>
    public ContactId? Contact { get; }

    /// <summary>往來擷取的項目的位址（<see cref="ContactAddresses.Normalize"/> 處理過）；手動聯絡人為 <see langword="null"/>。</summary>
    public string? Address { get; }

    /// <summary>是手動建立的聯絡人。</summary>
    public bool IsManual => Contact is not null;

    /// <summary>手動聯絡人的識別。</summary>
    public static ContactKey Manual(ContactId contact) => new(contact, null);

    /// <summary>往來擷取的項目的識別；位址以 <see cref="ContactAddresses.Normalize"/> 處理。</summary>
    /// <exception cref="ArgumentException">位址是空的。</exception>
    public static ContactKey Harvested(string address)
    {
        string normalized = ContactAddresses.Normalize(address);
        return normalized.Length > 0 ? new ContactKey(null, normalized) : throw new ArgumentException("An address is required.", nameof(address));
    }
}

/// <summary>聯絡人位址的比對形式。</summary>
public static class ContactAddresses
{
    /// <summary>
    /// 比對用的形式：去掉前後空白後轉為小寫，與收件者歷史保存的位址相同，所以手動聯絡人、往來擷取與隱藏的位址可以互相比對。
    /// </summary>
    public static string Normalize(string? address) => (address ?? string.Empty).Trim().ToLowerInvariant();
}

/// <summary>
/// 手動聯絡人的欄位，也是新增與編輯的輸入。兩份欄位的每個值（含清單的順序）都相同時相等。
/// </summary>
public sealed record ContactFields
{
    /// <summary>顯示名稱；可以是空的，這時以主要的位址顯示。</summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>電子郵件位址，第一個是主要的。保存時至少要有一個合法的位址（<see cref="ContactValidation.Validate"/>）。</summary>
    public IReadOnlyList<string> EmailAddresses { get; init; } = [];

    /// <summary>電話，依輸入的順序。</summary>
    public IReadOnlyList<string> PhoneNumbers { get; init; } = [];

    /// <summary>公司。</summary>
    public string Company { get; init; } = string.Empty;

    /// <summary>職稱。</summary>
    public string JobTitle { get; init; } = string.Empty;

    /// <summary>備註；可以有多行，換行一律是 <c>\n</c>。</summary>
    public string Note { get; init; } = string.Empty;

    /// <summary>
    /// 保存的形式：每個文字欄位與清單的項目去掉前後空白，清單中空白的項目去掉，備註的換行統一為 <c>\n</c>。
    /// 不去除重複的位址（重複由 <see cref="ContactValidation.Validate"/> 回報）。
    /// </summary>
    public ContactFields Normalize() => new()
    {
        DisplayName = DisplayName.Trim(),
        EmailAddresses = Clean(EmailAddresses),
        PhoneNumbers = Clean(PhoneNumbers),
        Company = Company.Trim(),
        JobTitle = JobTitle.Trim(),
        Note = Note.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim(),
    };

    public bool Equals(ContactFields? other) =>
        other is not null
        && DisplayName == other.DisplayName
        && EmailAddresses.SequenceEqual(other.EmailAddresses, StringComparer.Ordinal)
        && PhoneNumbers.SequenceEqual(other.PhoneNumbers, StringComparer.Ordinal)
        && Company == other.Company
        && JobTitle == other.JobTitle
        && Note == other.Note;

    public override int GetHashCode() => HashCode.Combine(DisplayName, EmailAddresses.Count, PhoneNumbers.Count, Company, JobTitle, Note);

    private static string[] Clean(IReadOnlyList<string> values) =>
        [.. values.Select(value => (value ?? string.Empty).Trim()).Where(value => value.Length > 0)];
}

/// <summary>一個手動建立的聯絡人。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="Fields">欄位（保存的形式，見 <see cref="ContactFields.Normalize"/>）。</param>
/// <param name="CreatedAt">建立的時間。</param>
/// <param name="ModifiedAt">最後修改的時間。</param>
public sealed record Contact(ContactId Id, ContactFields Fields, DateTimeOffset CreatedAt, DateTimeOffset ModifiedAt);

/// <summary>
/// 聯絡人清單的一列：手動的聯絡人，或沒有手動聯絡人的往來擷取位址。
/// </summary>
/// <param name="Key">項目的識別。</param>
/// <param name="DisplayName">顯示名稱；可以是空的。往來擷取的項目是各帳號中最近一次往來看到的名稱。</param>
/// <param name="Addresses">位址，至少一個，第一個是主要的；往來擷取的項目只有一個。</param>
/// <param name="IsHidden">往來擷取的位址已被隱藏；手動聯絡人一律為否。</param>
public sealed record ContactSummary(ContactKey Key, string DisplayName, IReadOnlyList<string> Addresses, bool IsHidden)
{
    /// <summary>主要的位址。</summary>
    public string PrimaryAddress => Addresses[0];

    /// <summary>清單顯示與排序用的名稱：顯示名稱，沒有時是主要的位址。</summary>
    public string Title => string.IsNullOrWhiteSpace(DisplayName) ? PrimaryAddress : DisplayName;
}

/// <summary>一個帳號與聯絡人的一個位址的往來紀錄（收件者歷史）。</summary>
/// <param name="Account">帳號。</param>
/// <param name="AccountName">帳號的顯示名稱，沒有時是帳號的位址。</param>
/// <param name="Address">聯絡人的位址（轉為小寫）。</param>
/// <param name="SentCount">帳號寄給這個位址的郵件數。</param>
/// <param name="ReceivedCount">帳號收到、有這個位址參與的郵件數。</param>
/// <param name="LastSeenAt">最近一封往來郵件的收信時間。</param>
public sealed record ContactInteraction(AccountId Account, string AccountName, string Address, long SentCount, long ReceivedCount, DateTimeOffset LastSeenAt);

/// <summary>聯絡人的詳情。</summary>
/// <param name="Summary">清單中的那一列。</param>
/// <param name="Contact">手動聯絡人的完整欄位；往來擷取的項目為 <see langword="null"/>（唯讀，只有名稱與位址）。</param>
/// <param name="Interactions">每個帳號與每個位址的往來紀錄，依帳號的順序、再依位址；沒有往來時是空的。</param>
/// <param name="RecentThreads">
/// 近期往來的討論串：所有帳號的所有郵件中寄件者或收件者是聯絡人任何一個位址的討論串，依最後時間由新到舊，
/// 最多 <see cref="RecentThreadLimit"/> 個。只由本機查詢產生，不在伺服器上搜尋。
/// </param>
public sealed record ContactDetails(
    ContactSummary Summary,
    Contact? Contact,
    IReadOnlyList<ContactInteraction> Interactions,
    IReadOnlyList<ThreadSummary> RecentThreads)
{
    /// <summary>近期往來的討論串最多列出的數量。</summary>
    public const int RecentThreadLimit = 20;
}

/// <summary>匯入 vCard 的結果。</summary>
/// <param name="Cards">檔案中讀到的卡片數。</param>
/// <param name="Created">新增的手動聯絡人數。</param>
/// <param name="Updated">以位址合併到既有手動聯絡人、而且補上了內容的卡片數。</param>
/// <param name="Unchanged">合併到既有手動聯絡人、但沒有任何新內容的卡片數（例如再次匯入同一個檔案）。</param>
/// <param name="Skipped">沒有任何合法電子郵件位址而略過的卡片數。</param>
public sealed record ContactImportResult(int Cards, int Created, int Updated, int Unchanged, int Skipped)
{
    /// <summary>超過通訊錄的欄位數量上限、或是通訊錄不支援的欄位而略過的值的數量。</summary>
    public int DroppedValues { get; init; }
}

/// <summary>匯出 vCard 的結果。</summary>
/// <param name="Content">vCard 3.0 的檔案內容（UTF-8、不含 BOM、CRLF 換行）。</param>
/// <param name="Count">匯出的卡片數。</param>
public sealed record ContactExport(byte[] Content, int Count);
