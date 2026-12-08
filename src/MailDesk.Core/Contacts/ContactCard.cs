using System.Globalization;
using System.Text;

namespace MailDesk.Core.Contacts;

/// <summary>電子郵件位址的種類。</summary>
public enum ContactEmailKind
{
    /// <summary>其他（沒有標示住家或公司）。</summary>
    Other,

    /// <summary>住家。</summary>
    Home,

    /// <summary>公司。</summary>
    Work,
}

/// <summary>電話的種類。</summary>
public enum ContactPhoneKind
{
    /// <summary>其他（沒有標示下列任何一種）。</summary>
    Other,

    /// <summary>行動電話。</summary>
    Mobile,

    /// <summary>住家。</summary>
    Home,

    /// <summary>公司。</summary>
    Work,

    /// <summary>傳真。</summary>
    Fax,

    /// <summary>呼叫器。</summary>
    Pager,
}

/// <summary>地址的種類。</summary>
public enum ContactAddressKind
{
    /// <summary>其他（沒有標示住家或公司）。</summary>
    Other,

    /// <summary>住家。</summary>
    Home,

    /// <summary>公司。</summary>
    Work,
}

/// <summary>聯絡人的一個電子郵件位址。</summary>
/// <param name="Address">位址；讀取時不檢查格式。</param>
/// <param name="Kind">種類。</param>
public sealed record ContactEmail(string Address, ContactEmailKind Kind = ContactEmailKind.Other)
{
    /// <summary>保存的形式：位址去掉前後空白。</summary>
    public ContactEmail Normalize() => this with { Address = ContactCard.NormalizeText(Address) };
}

/// <summary>聯絡人的一個電話。</summary>
/// <param name="Number">號碼，依輸入的寫法（不轉換格式）。</param>
/// <param name="Kind">種類。</param>
public sealed record ContactPhone(string Number, ContactPhoneKind Kind = ContactPhoneKind.Other)
{
    /// <summary>保存的形式：號碼去掉前後空白。</summary>
    public ContactPhone Normalize() => this with { Number = ContactCard.NormalizeText(Number) };
}

/// <summary>聯絡人的一個結構化地址。</summary>
public sealed record ContactPostalAddress
{
    /// <summary>街道；可以有多行，換行一律是 <c>\n</c>。</summary>
    public string Street { get; init; } = string.Empty;

    /// <summary>城市。</summary>
    public string City { get; init; } = string.Empty;

    /// <summary>州或省。</summary>
    public string Region { get; init; } = string.Empty;

    /// <summary>郵遞區號。</summary>
    public string PostalCode { get; init; } = string.Empty;

    /// <summary>國家。</summary>
    public string Country { get; init; } = string.Empty;

    /// <summary>種類。</summary>
    public ContactAddressKind Kind { get; init; }

    /// <summary>街道、城市、州或省、郵遞區號、國家都是空的（種類不算）。</summary>
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Street) && string.IsNullOrWhiteSpace(City) && string.IsNullOrWhiteSpace(Region)
        && string.IsNullOrWhiteSpace(PostalCode) && string.IsNullOrWhiteSpace(Country);

    /// <summary>保存的形式：每個部分去掉前後空白，街道的換行統一為 <c>\n</c>。</summary>
    public ContactPostalAddress Normalize() => this with
    {
        Street = ContactCard.NormalizeMultiline(Street),
        City = ContactCard.NormalizeText(City),
        Region = ContactCard.NormalizeText(Region),
        PostalCode = ContactCard.NormalizeText(PostalCode),
        Country = ContactCard.NormalizeText(Country),
    };
}

/// <summary>結構化的姓名。</summary>
public sealed record ContactName
{
    /// <summary>沒有任何部分的姓名。</summary>
    public static ContactName Empty { get; } = new();

    /// <summary>前綴（稱謂，例如 Dr.）。</summary>
    public string Prefix { get; init; } = string.Empty;

    /// <summary>名。</summary>
    public string Given { get; init; } = string.Empty;

    /// <summary>中間名。</summary>
    public string Middle { get; init; } = string.Empty;

    /// <summary>姓。</summary>
    public string Family { get; init; } = string.Empty;

    /// <summary>後綴（例如 Jr.）。</summary>
    public string Suffix { get; init; } = string.Empty;

    /// <summary>每個部分都是空的。</summary>
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Prefix) && string.IsNullOrWhiteSpace(Given) && string.IsNullOrWhiteSpace(Middle)
        && string.IsNullOrWhiteSpace(Family) && string.IsNullOrWhiteSpace(Suffix);

    /// <summary>保存的形式：每個部分去掉前後空白。</summary>
    public ContactName Normalize() => new()
    {
        Prefix = ContactCard.NormalizeText(Prefix),
        Given = ContactCard.NormalizeText(Given),
        Middle = ContactCard.NormalizeText(Middle),
        Family = ContactCard.NormalizeText(Family),
        Suffix = ContactCard.NormalizeText(Suffix),
    };
}

/// <summary>生日；年份可以沒有（例如只知道月日）。</summary>
/// <param name="Year">年份（1 到 9999）；不知道時為 <see langword="null"/>。</param>
/// <param name="Month">月（1 到 12）。</param>
/// <param name="Day">日；沒有年份時以閏年判斷，所以 2 月 29 日合法。</param>
public readonly record struct ContactBirthday(int? Year, int Month, int Day)
{
    /// <summary>年份（1 到 9999）；不知道時為 <see langword="null"/>。</summary>
    public int? Year { get; init; } = Year is null or (>= 1 and <= 9999) ? Year : throw new ArgumentOutOfRangeException(nameof(Year));

    /// <summary>月（1 到 12）。</summary>
    public int Month { get; init; } = Month is >= 1 and <= 12 ? Month : throw new ArgumentOutOfRangeException(nameof(Month));

    /// <summary>日。</summary>
    public int Day { get; init; } = IsValid(Year, Month, Day) ? Day : throw new ArgumentOutOfRangeException(nameof(Day));

    /// <summary>年月日是否構成一個存在的日期；沒有年份時以閏年判斷。</summary>
    public static bool IsValid(int? year, int month, int day) =>
        year is null or (>= 1 and <= 9999)
        && month is >= 1 and <= 12
        && day >= 1 && day <= DateTime.DaysInMonth(year ?? 2000, month);
}

/// <summary><see cref="ContactCard"/> 的欄位，每個欄位一個旗標；用來描述變更了哪些欄位。</summary>
[Flags]
public enum ContactCardFields
{
    /// <summary>沒有任何欄位。</summary>
    None = 0,

    /// <summary><see cref="ContactCard.DisplayName"/>。</summary>
    DisplayName = 1 << 0,

    /// <summary><see cref="ContactCard.Name"/>（結構化姓名的所有部分）。</summary>
    Name = 1 << 1,

    /// <summary><see cref="ContactCard.Nickname"/>。</summary>
    Nickname = 1 << 2,

    /// <summary><see cref="ContactCard.Emails"/>（整個清單，含順序與種類）。</summary>
    Emails = 1 << 3,

    /// <summary><see cref="ContactCard.Phones"/>（整個清單）。</summary>
    Phones = 1 << 4,

    /// <summary><see cref="ContactCard.Addresses"/>（整個清單）。</summary>
    Addresses = 1 << 5,

    /// <summary><see cref="ContactCard.Urls"/>（整個清單）。</summary>
    Urls = 1 << 6,

    /// <summary><see cref="ContactCard.Organization"/>。</summary>
    Organization = 1 << 7,

    /// <summary><see cref="ContactCard.Department"/>。</summary>
    Department = 1 << 8,

    /// <summary><see cref="ContactCard.JobTitle"/>。</summary>
    JobTitle = 1 << 9,

    /// <summary><see cref="ContactCard.Birthday"/>。</summary>
    Birthday = 1 << 10,

    /// <summary><see cref="ContactCard.Note"/>。</summary>
    Note = 1 << 11,

    /// <summary><see cref="ContactCard.HasPhoto"/>。</summary>
    Photo = 1 << 12,

    /// <summary>所有欄位。</summary>
    All = (1 << 13) - 1,
}

/// <summary>
/// 聯絡人的完整欄位：所有來源（這台電腦、vCard、各供應者）共用的正規化形式。不可變，兩份欄位的每個值（含清單的順序與種類）都相同時相等。
/// </summary>
/// <remarks>
/// 欄位以 <see cref="ChangedFields"/> 比較出變更了哪些，再以 <see cref="With"/> 把那些欄位的值套用到另一份欄位上；
/// 同步時「使用者變更的欄位以本機為準、其他欄位取伺服器的」就是這兩個方法的組合。
/// 相片本身不在這裡，只記錄有沒有相片（相片留在原文中）。
/// </remarks>
public sealed record ContactCard
{
    /// <summary>沒有任何欄位的聯絡人。</summary>
    public static ContactCard Empty { get; } = new();

    /// <summary>顯示名稱；可以是空的，這時以 <see cref="ResolveDisplayName"/> 決定顯示的名稱。</summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>結構化的姓名。</summary>
    public ContactName Name { get; init; } = ContactName.Empty;

    /// <summary>暱稱。</summary>
    public string Nickname { get; init; } = string.Empty;

    /// <summary>電子郵件位址，第一個是主要的。</summary>
    public IReadOnlyList<ContactEmail> Emails { get; init; } = [];

    /// <summary>電話，依原本的順序。</summary>
    public IReadOnlyList<ContactPhone> Phones { get; init; } = [];

    /// <summary>地址，依原本的順序。</summary>
    public IReadOnlyList<ContactPostalAddress> Addresses { get; init; } = [];

    /// <summary>網址，依原本的順序。</summary>
    public IReadOnlyList<string> Urls { get; init; } = [];

    /// <summary>公司。</summary>
    public string Organization { get; init; } = string.Empty;

    /// <summary>部門。</summary>
    public string Department { get; init; } = string.Empty;

    /// <summary>職稱。</summary>
    public string JobTitle { get; init; } = string.Empty;

    /// <summary>生日；沒有時為 <see langword="null"/>。</summary>
    public ContactBirthday? Birthday { get; init; }

    /// <summary>備註；可以有多行，換行一律是 <c>\n</c>。</summary>
    public string Note { get; init; } = string.Empty;

    /// <summary>原文中有相片。相片本身不在欄位中，也不能以欄位新增。</summary>
    public bool HasPhoto { get; init; }

    /// <summary>
    /// 保存的形式：每個值去掉前後空白，清單中空白的項目去掉（地址是每個部分都空白時），備註與街道的換行統一為 <c>\n</c>。
    /// 不去除重複的位址。
    /// </summary>
    public ContactCard Normalize() => new()
    {
        DisplayName = NormalizeText(DisplayName),
        Name = Name.Normalize(),
        Nickname = NormalizeText(Nickname),
        Emails = [.. Emails.Select(email => email.Normalize()).Where(email => email.Address.Length > 0)],
        Phones = [.. Phones.Select(phone => phone.Normalize()).Where(phone => phone.Number.Length > 0)],
        Addresses = [.. Addresses.Select(address => address.Normalize()).Where(address => !address.IsEmpty)],
        Urls = [.. Urls.Select(NormalizeText).Where(url => url.Length > 0)],
        Organization = NormalizeText(Organization),
        Department = NormalizeText(Department),
        JobTitle = NormalizeText(JobTitle),
        Birthday = Birthday,
        Note = NormalizeMultiline(Note),
        HasPhoto = HasPhoto,
    };

    /// <summary>
    /// 顯示用的名稱：顯示名稱；空的時以結構化姓名依 <paramref name="culture"/> 的順序組成；再沒有時依序取暱稱、公司、主要的位址；都沒有時是空字串。
    /// </summary>
    /// <param name="culture">
    /// 介面語言。中文（語言代碼 <c>zh</c>）姓在前、名在後，兩者相接處都是中日韓文字時不加空白（「王小明」），否則以一個空白分隔；
    /// 其他語言名在前、姓在後，以一個空白分隔。只用姓與名，前綴、中間名與後綴不放進名稱。不讀取目前執行緒的文化。
    /// </param>
    public string ResolveDisplayName(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        string displayName = NormalizeText(DisplayName);
        if (displayName.Length > 0)
        {
            return displayName;
        }

        string family = NormalizeText(Name.Family);
        string given = NormalizeText(Name.Given);
        string composed;
        if (culture.TwoLetterISOLanguageName == "zh")
        {
            string separator = family.Length > 0 && given.Length > 0 && IsCjk(LastRune(family)) && IsCjk(FirstRune(given)) ? string.Empty : " ";
            composed = family.Length > 0 && given.Length > 0 ? family + separator + given : family + given;
        }
        else
        {
            composed = string.Join(' ', new[] { given, family }.Where(part => part.Length > 0));
        }

        return new[] { composed, NormalizeText(Nickname), NormalizeText(Organization), Emails.Select(email => NormalizeText(email.Address)).FirstOrDefault() ?? string.Empty }
            .FirstOrDefault(candidate => candidate.Length > 0) ?? string.Empty;
    }

    /// <summary>兩份欄位中值不同的欄位（以序數比較，清單比較每個項目與順序）；相同時是 <see cref="ContactCardFields.None"/>。</summary>
    public ContactCardFields ChangedFields(ContactCard other)
    {
        ArgumentNullException.ThrowIfNull(other);
        ContactCardFields changed = ContactCardFields.None;
        changed |= DisplayName == other.DisplayName ? 0 : ContactCardFields.DisplayName;
        changed |= Equals(Name, other.Name) ? 0 : ContactCardFields.Name;
        changed |= Nickname == other.Nickname ? 0 : ContactCardFields.Nickname;
        changed |= Emails.SequenceEqual(other.Emails) ? 0 : ContactCardFields.Emails;
        changed |= Phones.SequenceEqual(other.Phones) ? 0 : ContactCardFields.Phones;
        changed |= Addresses.SequenceEqual(other.Addresses) ? 0 : ContactCardFields.Addresses;
        changed |= Urls.SequenceEqual(other.Urls, StringComparer.Ordinal) ? 0 : ContactCardFields.Urls;
        changed |= Organization == other.Organization ? 0 : ContactCardFields.Organization;
        changed |= Department == other.Department ? 0 : ContactCardFields.Department;
        changed |= JobTitle == other.JobTitle ? 0 : ContactCardFields.JobTitle;
        changed |= Birthday == other.Birthday ? 0 : ContactCardFields.Birthday;
        changed |= Note == other.Note ? 0 : ContactCardFields.Note;
        changed |= HasPhoto == other.HasPhoto ? 0 : ContactCardFields.Photo;
        return changed;
    }

    /// <summary>
    /// 這份欄位，但 <paramref name="fields"/> 指定的欄位改為 <paramref name="source"/> 的值；其他欄位不變。
    /// </summary>
    public ContactCard With(ContactCard source, ContactCardFields fields)
    {
        ArgumentNullException.ThrowIfNull(source);
        return this with
        {
            DisplayName = Has(fields, ContactCardFields.DisplayName) ? source.DisplayName : DisplayName,
            Name = Has(fields, ContactCardFields.Name) ? source.Name : Name,
            Nickname = Has(fields, ContactCardFields.Nickname) ? source.Nickname : Nickname,
            Emails = Has(fields, ContactCardFields.Emails) ? source.Emails : Emails,
            Phones = Has(fields, ContactCardFields.Phones) ? source.Phones : Phones,
            Addresses = Has(fields, ContactCardFields.Addresses) ? source.Addresses : Addresses,
            Urls = Has(fields, ContactCardFields.Urls) ? source.Urls : Urls,
            Organization = Has(fields, ContactCardFields.Organization) ? source.Organization : Organization,
            Department = Has(fields, ContactCardFields.Department) ? source.Department : Department,
            JobTitle = Has(fields, ContactCardFields.JobTitle) ? source.JobTitle : JobTitle,
            Birthday = Has(fields, ContactCardFields.Birthday) ? source.Birthday : Birthday,
            Note = Has(fields, ContactCardFields.Note) ? source.Note : Note,
            HasPhoto = Has(fields, ContactCardFields.Photo) ? source.HasPhoto : HasPhoto,
        };
    }

    /// <summary>
    /// 由手動聯絡人的六個欄位建立：顯示名稱、位址與電話（種類為其他）、公司、職稱、備註；其他欄位是空的。
    /// </summary>
    public static ContactCard FromFields(ContactFields fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return new ContactCard
        {
            DisplayName = fields.DisplayName,
            Emails = [.. fields.EmailAddresses.Select(address => new ContactEmail(address))],
            Phones = [.. fields.PhoneNumbers.Select(number => new ContactPhone(number))],
            Organization = fields.Company,
            JobTitle = fields.JobTitle,
            Note = fields.Note,
        };
    }

    /// <summary>
    /// 轉為手動聯絡人的六個欄位：顯示名稱、位址與電話（依順序，不含種類）、公司（<see cref="Organization"/>）、職稱、備註；
    /// 其他欄位（結構化姓名、暱稱、地址、網址、部門、生日、相片）丟棄。
    /// </summary>
    public ContactFields ToFields() => new()
    {
        DisplayName = DisplayName,
        EmailAddresses = [.. Emails.Select(email => email.Address)],
        PhoneNumbers = [.. Phones.Select(phone => phone.Number)],
        Company = Organization,
        JobTitle = JobTitle,
        Note = Note,
    };

    public bool Equals(ContactCard? other) =>
        other is not null && ChangedFields(other) == ContactCardFields.None;

    public override int GetHashCode() =>
        HashCode.Combine(DisplayName, Name, Emails.Count, Phones.Count, Addresses.Count, Organization, JobTitle, Note);

    /// <summary>單行文字的保存形式：去掉前後空白；<see langword="null"/> 視為空字串。</summary>
    internal static string NormalizeText(string? value) => (value ?? string.Empty).Trim();

    /// <summary>多行文字的保存形式：換行統一為 <c>\n</c>，再去掉前後空白。</summary>
    internal static string NormalizeMultiline(string? value) =>
        (value ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();

    private static bool Has(ContactCardFields fields, ContactCardFields field) => (fields & field) != 0;

    private static Rune FirstRune(string text) => text.EnumerateRunes().First();

    private static Rune LastRune(string text) => text.EnumerateRunes().Last();

    /// <summary>平假名、片假名、中日韓統一表意文字（含擴充）、韓文音節或相容表意文字。</summary>
    private static bool IsCjk(Rune rune) =>
        rune.Value is (>= 0x3040 and <= 0x30FF)
            or (>= 0x3400 and <= 0x9FFF)
            or (>= 0xAC00 and <= 0xD7AF)
            or (>= 0xF900 and <= 0xFAFF)
            or (>= 0x20000 and <= 0x3FFFF);
}
