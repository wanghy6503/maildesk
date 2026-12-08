using System.Globalization;
using MailDesk.Core.Compose;
using MailDesk.Core.Contacts;

namespace MailDesk.Infrastructure.Contacts.VCard;

/// <summary>以資源表示的群組卡片的形式。</summary>
public enum VCardGroupForm
{
    /// <summary>vCard 4 的 <c>KIND:group</c> 加上 <c>MEMBER:urn:uuid:…</c>。</summary>
    Kind,

    /// <summary>Apple 的 <c>X-ADDRESSBOOKSERVER-KIND:group</c> 加上 <c>X-ADDRESSBOOKSERVER-MEMBER:urn:uuid:…</c>。</summary>
    AddressBookServer,
}

/// <summary>一張 vCard 讀出的內容：欄位、<c>UID</c>，以及群組卡片的形式與成員。</summary>
public sealed class VCardContact
{
    internal VCardContact(ContactCard card, string? uid, VCardGroupForm? groupForm, IReadOnlyList<string> memberUids)
    {
        Card = card;
        Uid = uid;
        GroupForm = groupForm;
        MemberUids = memberUids;
    }

    /// <summary>欄位（<see cref="ContactCard.Normalize"/> 的形式）。</summary>
    public ContactCard Card { get; }

    /// <summary>
    /// <c>UID</c>，去掉 <c>urn:uuid:</c> 前綴（與 <see cref="MemberUids"/> 的形式相同，可以直接比對；UUID 比對時不分大小寫）；
    /// 沒有時為 <see langword="null"/>。
    /// </summary>
    public string? Uid { get; }

    /// <summary>群組卡片的形式；不是群組卡片時為 <see langword="null"/>。</summary>
    public VCardGroupForm? GroupForm { get; }

    /// <summary>是群組卡片。</summary>
    public bool IsGroup => GroupForm is not null;

    /// <summary>
    /// 群組成員的 <c>UID</c>（<c>MEMBER</c> 與 <c>X-ADDRESSBOOKSERVER-MEMBER</c> 中 <c>urn:uuid:</c> 形式的值，去掉前綴），依原文的順序；
    /// 其他形式的成員（例如 <c>mailto:</c>）不列出，留在原文中。不是群組卡片時是空的。
    /// </summary>
    public IReadOnlyList<string> MemberUids { get; }
}

/// <summary>
/// 聯絡人欄位與 vCard 的對應：讀出欄位、只改動變更的欄位地寫回、產生新卡片。
/// </summary>
/// <remarks>
/// <para>
/// 對應（每個單值欄位取第一個該名稱的屬性，群組前綴不影響對應）：顯示名稱 ↔ <c>FN</c>；結構化姓名 ↔ <c>N</c>（姓;名;中間名;前綴;後綴）；
/// 暱稱 ↔ <c>NICKNAME</c>；電子郵件 ↔ 每個 <c>EMAIL</c>（依偏好排列：<c>PREF</c> 參數的數字越小、或類型有 <c>pref</c> 的在前，其餘依原文的順序）；
/// 電話 ↔ 每個 <c>TEL</c>；地址 ↔ 每個 <c>ADR</c> 的街道、城市、州或省、郵遞區號、國家（郵政信箱與延伸地址兩個部分不對應、原樣保留）；
/// 網址 ↔ 每個 <c>URL</c>；公司與部門 ↔ <c>ORG</c> 的前兩個部分；職稱 ↔ <c>TITLE</c>；生日 ↔ <c>BDAY</c>；備註 ↔ <c>NOTE</c>；
/// 有相片 ↔ 有任何 <c>PHOTO</c>。值是空白的屬性不對應任何項目、原樣保留。
/// </para>
/// <para>
/// 種類由類型決定：住家 <c>home</c>、公司 <c>work</c>；電話另有行動 <c>cell</c>（以及 <c>mobile</c>、<c>iphone</c>）、傳真 <c>fax</c>、
/// 呼叫器 <c>pager</c>，同時有多種時依行動、傳真、呼叫器、公司、住家的順序取第一個；都沒有時是其他。
/// </para>
/// <para>
/// 生日讀取 <c>YYYYMMDD</c>、<c>YYYY-MM-DD</c>（可以帶時間）、沒有年份的 <c>--MMDD</c> 與 <c>--MM-DD</c>，以及 Apple 以
/// <c>X-APPLE-OMIT-YEAR</c> 參數標示不使用的年份；寫入時 4.0 用 <c>YYYYMMDD</c> 與 <c>--MMDD</c>，3.0 用 <c>YYYY-MM-DD</c>，
/// 沒有年份時用 <c>X-APPLE-OMIT-YEAR=1604</c> 與 <c>1604-MM-DD</c>（1604 是閏年，所以 2 月 29 日也能表示）。無法解讀的 <c>BDAY</c> 讀為沒有生日、原樣保留。
/// </para>
/// </remarks>
public static class VCardContacts
{
    /// <summary>新卡片的 <c>PRODID</c>。</summary>
    public const string ProductId = "-//MailDesk//Contacts//EN";

    /// <summary>Apple 表示「沒有年份」時使用的年份。</summary>
    private const int OmittedYear = 1604;

    private const string UrnUuid = "urn:uuid:";

    private static readonly string[] MobileTypes = ["cell", "mobile", "iphone"];

    private static readonly string[] KindTypes = ["home", "work", "other"];

    private static readonly string[] PhoneKindTypes = ["cell", "mobile", "iphone", "home", "work", "fax", "pager", "other"];

    /// <summary>讀出欄位、<c>UID</c> 與群組的資訊。2.1 的卡片也可以讀取。</summary>
    public static VCardContact Read(VCardDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        IReadOnlyList<VCardProperty> properties = document.Properties;
        VCardVersion version = document.Version;
        List<string> name = Components(First(properties, "N"), version);
        List<string> organization = Components(First(properties, "ORG"), version);
        var card = new ContactCard
        {
            DisplayName = Text(First(properties, "FN"), version),
            Name = new ContactName
            {
                Family = Part(name, 0),
                Given = Part(name, 1),
                Middle = Part(name, 2),
                Prefix = Part(name, 3),
                Suffix = Part(name, 4),
            },
            Nickname = Text(First(properties, "NICKNAME"), version),
            Emails = [.. Emails(properties, version).Select(bound => bound.Item)],
            Phones = [.. Phones(properties, version).Select(bound => bound.Item)],
            Addresses = [.. Addresses(properties, version).Select(bound => bound.Item)],
            Urls = [.. Urls(properties, version).Select(bound => bound.Item)],
            Organization = Part(organization, 0),
            Department = Part(organization, 1),
            JobTitle = Text(First(properties, "TITLE"), version),
            Birthday = First(properties, "BDAY") is { } birthday ? ParseBirthday(birthday, version) : null,
            Note = Text(First(properties, "NOTE"), version),
            HasPhoto = properties.Any(property => property.Is("PHOTO")),
        }.Normalize();

        string? uid = First(properties, "UID") is { } uidProperty ? StripUrnUuid(Text(uidProperty, version)) : null;
        VCardGroupForm? form = properties.Any(property => property.Is("KIND") && IsGroupValue(property, version)) ? VCardGroupForm.Kind
            : properties.Any(property => property.Is("X-ADDRESSBOOKSERVER-KIND") && IsGroupValue(property, version)) ? VCardGroupForm.AddressBookServer
            : null;
        IReadOnlyList<string> members = form is null ? [] : [.. Members(properties).Select(bound => bound.Item)];
        return new VCardContact(card, string.IsNullOrEmpty(uid) ? null : uid, form, members);
    }

    /// <summary>
    /// 把 <paramref name="before"/> 與 <paramref name="after"/> 不同的欄位寫入卡片，只改動那些欄位對應的屬性；其他屬性
    /// （包含不認得的屬性、參數、群組前綴、<c>PHOTO</c>、<c>CATEGORIES</c>、<c>REV</c>、<c>PRODID</c>）原樣保留。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <paramref name="before"/> 與 <paramref name="after"/>（都先正規化）只決定哪些欄位變更；要改動哪些屬性依卡片目前的內容決定，
    /// 所以可以把同一份變更套用在伺服器較新的版本上。
    /// </para>
    /// <para>
    /// 修改一個值時保留它的參數與群組前綴（Quoted-Printable 與 <c>CHARSET</c> 除外，因為新的值是 UTF-8 的文字；地址另外去掉描述舊值的
    /// <c>LABEL</c>；<c>VALUE=uri</c> 的電話改為文字），種類改變時只改寫類型中表示種類的值。刪除一個值時刪除整個屬性，以及只屬於它的群組前綴的
    /// 伴隨屬性（例如 <c>item1.X-ABLabel</c>）。新的值加在同一個欄位的前一個項目之後，沒有時加在最後。
    /// </para>
    /// <para>
    /// <c>FN</c> 一定保留：顯示名稱改為空白時寫入空白的 <c>FN</c>（讀回時顯示名稱是空的）。結構化姓名改為空白時，3.0 保留五個空白部分的 <c>N</c>，
    /// 4.0 刪除 <c>N</c>。<c>FN</c> 與 <c>N</c> 各自依顯示名稱與結構化姓名更新，不互相推導。相片不能新增；改為沒有相片時刪除 <c>PHOTO</c>。
    /// </para>
    /// <para>
    /// 主要的電子郵件改變、而偏好的標示會讓讀回的順序不同時，去掉這些位址的偏好標示，改為只標示第一個（3.0 是類型的 <c>pref</c>，4.0 是 <c>PREF=1</c>）。
    /// </para>
    /// </remarks>
    /// <exception cref="NotSupportedException">卡片是 2.1（<see cref="VCardDocument.SupportsWriteBack"/> 為否）。</exception>
    public static VCardDocument Apply(VCardDocument document, ContactCard before, ContactCard after)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (!document.SupportsWriteBack)
        {
            throw new NotSupportedException("Only vCard 3.0 and 4.0 cards can be written back.");
        }

        ContactCard target = after.Normalize();
        ContactCardFields changed = before.Normalize().ChangedFields(target);
        if (changed == ContactCardFields.None)
        {
            return document;
        }

        var editor = new VCardEditor(document.Version, document.Properties);
        bool modern = document.Version == VCardVersion.Version40;
        if (Has(changed, ContactCardFields.DisplayName))
        {
            editor.SetText("FN", target.DisplayName, keepWhenEmpty: true);
        }

        if (Has(changed, ContactCardFields.Name))
        {
            SetName(editor, target.Name);
        }

        if (Has(changed, ContactCardFields.Nickname))
        {
            editor.SetText("NICKNAME", target.Nickname);
        }

        if (Has(changed, ContactCardFields.Emails))
        {
            editor.ApplyList(
                properties => Emails(properties, editor.Version),
                target.Emails,
                (current, wanted) => current.Address == wanted.Address,
                (property, current, wanted) => ModifyEmail(property, current, wanted, modern),
                email => VCardProperty.Create(null, "EMAIL", NewTypes(modern ? [] : ["INTERNET"], KindType(email.Kind, modern)), VCardSyntax.Escape(email.Address)),
                (_, ordered) => MarkPreferred(editor, ordered, modern));
        }

        if (Has(changed, ContactCardFields.Phones))
        {
            editor.ApplyList(
                properties => Phones(properties, editor.Version),
                target.Phones,
                (current, wanted) => current.Number == wanted.Number,
                (property, current, wanted) => ModifyPhone(property, current, wanted, modern),
                phone => VCardProperty.Create(null, "TEL", NewTypes([], PhoneType(phone.Kind, modern)), VCardSyntax.Escape(phone.Number)));
        }

        if (Has(changed, ContactCardFields.Addresses))
        {
            editor.ApplyList(
                properties => Addresses(properties, editor.Version),
                target.Addresses,
                (current, wanted) => current == (wanted with { Kind = current.Kind }),
                (property, current, wanted) => ModifyAddress(property, current, wanted, modern),
                address => VCardProperty.Create(null, "ADR", NewTypes([], KindType(address.Kind, modern)), VCardEditor.ComposeComponents([.. Enumerable.Repeat(string.Empty, 7)], AddressParts(address))));
        }

        if (Has(changed, ContactCardFields.Urls))
        {
            editor.ApplyList(
                properties => Urls(properties, editor.Version),
                target.Urls,
                (current, wanted) => current == wanted,
                (property, _, wanted) => property.WithValue(wanted),
                url => VCardProperty.Create(null, "URL", [], url));
        }

        if (Has(changed, ContactCardFields.Organization | ContactCardFields.Department))
        {
            editor.SetComponents("ORG", [(0, target.Organization), (1, target.Department)], deleteWhenEmpty: true, minimumComponents: 1);
        }

        if (Has(changed, ContactCardFields.JobTitle))
        {
            editor.SetText("TITLE", target.JobTitle);
        }

        if (Has(changed, ContactCardFields.Birthday))
        {
            SetBirthday(editor, target.Birthday, modern);
        }

        if (Has(changed, ContactCardFields.Note))
        {
            editor.SetText("NOTE", target.Note);
        }

        if (Has(changed, ContactCardFields.Photo) && !target.HasPhoto)
        {
            editor.Remove([.. editor.Properties.Where(property => property.Is("PHOTO"))]);
        }

        return editor.ToDocument();
    }

    /// <summary>
    /// 產生一張新卡片：<c>PRODID</c>、以 <paramref name="random"/> 產生的 UUID 作為 <c>UID</c>（4.0 寫成 <c>urn:uuid:</c> 的形式）、
    /// <c>FN</c>（顯示名稱，可以是空白）、3.0 一定有的 <c>N</c>，以及每個有值的欄位。讀回時得到 <paramref name="card"/> 正規化後的欄位
    /// （相片除外：新卡片沒有相片）。
    /// </summary>
    /// <param name="card">欄位。</param>
    /// <param name="version">3.0 或 4.0（通訊錄的能力描述決定）。</param>
    /// <param name="random">亂數來源；正式環境傳入密碼學等級的來源（例如 <c>RandomNumberGenerator.Fill</c>）。</param>
    public static VCardDocument Create(ContactCard card, VCardVersion version, RandomFill random)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(random);
        ContactCard target = card.Normalize() with { HasPhoto = false };
        var skeleton = new VCardEditor(Writable(version), [.. Header(version, random), VCardProperty.Create(null, "FN", [], VCardSyntax.Escape(target.DisplayName))]);
        if (version == VCardVersion.Version30 || !target.Name.IsEmpty)
        {
            SetName(skeleton, target.Name);
        }

        VCardDocument document = skeleton.ToDocument();
        return Apply(document, Read(document).Card, target);
    }

    /// <summary>以亂數產生第 4 版的 UUID（小寫、含連字號）。</summary>
    internal static string NewUuid(RandomFill random)
    {
        Span<byte> bytes = stackalloc byte[16];
        random(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true).ToString("D", CultureInfo.InvariantCulture);
    }

    /// <summary>新卡片開頭的 <c>PRODID</c> 與 <c>UID</c>。</summary>
    internal static IEnumerable<VCardProperty> Header(VCardVersion version, RandomFill random)
    {
        string uuid = NewUuid(random);
        yield return VCardProperty.Create(null, "PRODID", [], ProductId);
        yield return VCardProperty.Create(null, "UID", [], version == VCardVersion.Version40 ? UrnUuid + uuid : uuid);
    }

    /// <summary>新卡片只能是 3.0 或 4.0。</summary>
    internal static VCardVersion Writable(VCardVersion version) =>
        version is VCardVersion.Version30 or VCardVersion.Version40 ? version : throw new ArgumentOutOfRangeException(nameof(version), version, "New cards are vCard 3.0 or 4.0.");

    /// <summary>去掉 <c>urn:uuid:</c> 前綴（不分大小寫）與前後空白。</summary>
    internal static string StripUrnUuid(string value)
    {
        string trimmed = value.Trim();
        return trimmed.StartsWith(UrnUuid, StringComparison.OrdinalIgnoreCase) ? trimmed[UrnUuid.Length..].Trim() : trimmed;
    }

    /// <summary>群組成員的屬性（兩種形式）與它們 <c>urn:uuid:</c> 形式的 <c>UID</c>，依原文的順序。</summary>
    internal static List<VCardBound<string>> Members(IReadOnlyList<VCardProperty> properties) =>
    [
        .. properties
            .Where(property => property.Is("MEMBER") || property.Is("X-ADDRESSBOOKSERVER-MEMBER"))
            .Where(property => property.Value.Trim().StartsWith(UrnUuid, StringComparison.OrdinalIgnoreCase))
            .Select(property => new VCardBound<string>(StripUrnUuid(property.Value), property))
            .Where(bound => bound.Item.Length > 0),
    ];

    /// <summary>結構化姓名寫入 <c>N</c>：空白時 3.0 保留五個空白部分，4.0 刪除。</summary>
    internal static void SetName(VCardEditor editor, ContactName name) =>
        editor.SetComponents(
            "N",
            [(0, name.Family), (1, name.Given), (2, name.Middle), (3, name.Prefix), (4, name.Suffix)],
            deleteWhenEmpty: editor.Version == VCardVersion.Version40,
            minimumComponents: 5);

    private static bool Has(ContactCardFields fields, ContactCardFields field) => (fields & field) != 0;

    private static VCardProperty? First(IReadOnlyList<VCardProperty> properties, string name) =>
        properties.FirstOrDefault(property => property.Is(name));

    private static bool Escaped(VCardVersion version) => version != VCardVersion.Version21;

    private static string Text(VCardProperty? property, VCardVersion version) =>
        property is null ? string.Empty : VCardSyntax.Unescape(property.Value, Escaped(version)).Trim();

    private static List<string> Components(VCardProperty? property, VCardVersion version) =>
        property is null ? [] : [.. VCardSyntax.SplitStructured(property.Value, ';').Select(part => VCardSyntax.Unescape(part, Escaped(version)).Trim())];

    private static string Part(List<string> components, int index) => index < components.Count ? components[index] : string.Empty;

    private static bool IsGroupValue(VCardProperty property, VCardVersion version) =>
        Text(property, version).Equals("group", StringComparison.OrdinalIgnoreCase);

    private static bool HasType(VCardProperty property, string type) =>
        VCardEditor.TypeTokens(property).Contains(type, StringComparer.OrdinalIgnoreCase);

    private static string StripScheme(string value, string scheme) =>
        value.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) ? value[scheme.Length..].Trim() : value;

    private static List<VCardBound<ContactEmail>> Emails(IReadOnlyList<VCardProperty> properties, VCardVersion version) =>
    [
        .. properties
            .Select((property, order) => (Property: property, Order: order))
            .Where(entry => entry.Property.Is("EMAIL"))
            .Select(entry => (Bound: new VCardBound<ContactEmail>(
                new ContactEmail(StripScheme(Text(entry.Property, version), "mailto:"), EmailKind(entry.Property)).Normalize(), entry.Property),
                Preference: Preference(entry.Property),
                entry.Order))
            .Where(entry => entry.Bound.Item.Address.Length > 0)
            .OrderBy(entry => entry.Preference)
            .ThenBy(entry => entry.Order)
            .Select(entry => entry.Bound),
    ];

    private static List<VCardBound<ContactPhone>> Phones(IReadOnlyList<VCardProperty> properties, VCardVersion version) =>
    [
        .. properties
            .Where(property => property.Is("TEL"))
            .Select(property => new VCardBound<ContactPhone>(new ContactPhone(StripScheme(Text(property, version), "tel:"), PhoneKind(property)).Normalize(), property))
            .Where(bound => bound.Item.Number.Length > 0),
    ];

    private static List<VCardBound<ContactPostalAddress>> Addresses(IReadOnlyList<VCardProperty> properties, VCardVersion version) =>
    [
        .. properties
            .Where(property => property.Is("ADR"))
            .Select(property =>
            {
                List<string> parts = Components(property, version);
                var address = new ContactPostalAddress
                {
                    Street = Part(parts, 2),
                    City = Part(parts, 3),
                    Region = Part(parts, 4),
                    PostalCode = Part(parts, 5),
                    Country = Part(parts, 6),
                    Kind = AddressKind(property),
                };
                return new VCardBound<ContactPostalAddress>(address.Normalize(), property);
            })
            .Where(bound => !bound.Item.IsEmpty),
    ];

    private static List<VCardBound<string>> Urls(IReadOnlyList<VCardProperty> properties, VCardVersion version) =>
    [
        .. properties
            .Where(property => property.Is("URL"))
            .Select(property => new VCardBound<string>(Text(property, version), property))
            .Where(bound => bound.Item.Length > 0),
    ];

    /// <summary>偏好的順序：<c>PREF</c> 參數的數字（越小越優先）、類型有 <c>pref</c> 時為 1，都沒有時最後。</summary>
    private static int Preference(VCardProperty property)
    {
        int preference = HasType(property, "pref") ? 1 : int.MaxValue;
        foreach (VCardParameter parameter in property.Parameters.Where(parameter => parameter.Is("PREF")))
        {
            if (int.TryParse(parameter.FirstValue, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
            {
                preference = Math.Min(preference, value);
            }
        }

        return preference;
    }

    private static ContactEmailKind EmailKind(VCardProperty property) =>
        HasType(property, "work") ? ContactEmailKind.Work : HasType(property, "home") ? ContactEmailKind.Home : ContactEmailKind.Other;

    private static ContactAddressKind AddressKind(VCardProperty property) =>
        HasType(property, "work") ? ContactAddressKind.Work : HasType(property, "home") ? ContactAddressKind.Home : ContactAddressKind.Other;

    private static ContactPhoneKind PhoneKind(VCardProperty property) =>
        MobileTypes.Any(type => HasType(property, type)) ? ContactPhoneKind.Mobile
        : HasType(property, "fax") ? ContactPhoneKind.Fax
        : HasType(property, "pager") ? ContactPhoneKind.Pager
        : HasType(property, "work") ? ContactPhoneKind.Work
        : HasType(property, "home") ? ContactPhoneKind.Home
        : ContactPhoneKind.Other;

    /// <summary>種類的類型值：3.0 用大寫、4.0 用小寫；其他沒有類型。</summary>
    private static string[] KindType(ContactEmailKind kind, bool modern) => kind switch
    {
        ContactEmailKind.Home => [Case("home", modern)],
        ContactEmailKind.Work => [Case("work", modern)],
        _ => [],
    };

    private static string[] KindType(ContactAddressKind kind, bool modern) => kind switch
    {
        ContactAddressKind.Home => [Case("home", modern)],
        ContactAddressKind.Work => [Case("work", modern)],
        _ => [],
    };

    private static string[] PhoneType(ContactPhoneKind kind, bool modern) => kind switch
    {
        ContactPhoneKind.Mobile => [Case("cell", modern)],
        ContactPhoneKind.Home => [Case("home", modern)],
        ContactPhoneKind.Work => [Case("work", modern)],
        ContactPhoneKind.Fax => [Case("fax", modern)],
        ContactPhoneKind.Pager => [Case("pager", modern)],
        _ => [],
    };

    private static string Case(string type, bool modern) => modern ? type : type.ToUpperInvariant();

    private static VCardParameter[] NewTypes(string[] fixedTypes, string[] kindTypes) =>
        fixedTypes.Length + kindTypes.Length == 0 ? [] : [VCardParameter.Create("TYPE", [.. fixedTypes, .. kindTypes])];

    private static VCardProperty ModifyEmail(VCardProperty property, ContactEmail current, ContactEmail wanted, bool modern)
    {
        VCardProperty modified = current.Address == wanted.Address ? property : property.WithValue(VCardSyntax.Escape(wanted.Address));
        return current.Kind == wanted.Kind ? modified
            : VCardEditor.WithTypes(modified, type => KindTypes.Contains(type, StringComparer.OrdinalIgnoreCase), KindType(wanted.Kind, modern));
    }

    private static VCardProperty ModifyPhone(VCardProperty property, ContactPhone current, ContactPhone wanted, bool modern)
    {
        // VALUE=uri 的值必須是 tel: 網址，使用者輸入的號碼（含空白等）不一定合法，所以改為文字的值
        VCardProperty modified = current.Number == wanted.Number ? property
            : property.Rebuild([.. property.Parameters.Where(parameter => !parameter.Is("VALUE"))], VCardSyntax.Escape(wanted.Number));
        if (current.Kind == wanted.Kind)
        {
            return modified;
        }

        bool voiceless = wanted.Kind is ContactPhoneKind.Fax or ContactPhoneKind.Pager;
        return VCardEditor.WithTypes(
            modified,
            type => PhoneKindTypes.Contains(type, StringComparer.OrdinalIgnoreCase) || (voiceless && type.Equals("voice", StringComparison.OrdinalIgnoreCase)),
            PhoneType(wanted.Kind, modern));
    }

    private static VCardProperty ModifyAddress(VCardProperty property, ContactPostalAddress current, ContactPostalAddress wanted, bool modern)
    {
        VCardProperty modified = property;
        if ((current with { Kind = wanted.Kind }) != wanted)
        {
            // LABEL 是整個地址排版後的文字，值改變之後不再正確
            string value = VCardEditor.ComposeComponents(VCardSyntax.SplitStructured(property.Value, ';'), AddressParts(wanted));
            modified = property.Rebuild([.. property.Parameters.Where(parameter => !parameter.Is("LABEL"))], value);
        }

        return current.Kind == wanted.Kind ? modified
            : VCardEditor.WithTypes(modified, type => KindTypes.Contains(type, StringComparer.OrdinalIgnoreCase), KindType(wanted.Kind, modern));
    }

    private static (int Index, string Value)[] AddressParts(ContactPostalAddress address) =>
        [(2, address.Street), (3, address.City), (4, address.Region), (5, address.PostalCode), (6, address.Country)];

    /// <summary>
    /// 讓讀回的電子郵件順序等於 <paramref name="ordered"/>：去掉這些位址的偏好標示（類型的 <c>pref</c> 與 <c>PREF</c> 參數），
    /// 有不只一個位址時標示第一個。
    /// </summary>
    private static void MarkPreferred(VCardEditor editor, IReadOnlyList<VCardProperty> ordered, bool modern)
    {
        for (int i = 0; i < ordered.Count; i++)
        {
            VCardProperty property = ordered[i];
            VCardProperty cleared = Preference(property) == int.MaxValue ? property
                : VCardEditor.WithTypes(property, type => type.Equals("pref", StringComparison.OrdinalIgnoreCase), [], "PREF");
            VCardProperty marked = i > 0 || ordered.Count < 2 ? cleared
                : modern ? cleared.Rebuild([.. cleared.Parameters, VCardParameter.Create("PREF", ["1"])], cleared.Value)
                : VCardEditor.WithTypes(cleared, _ => false, ["PREF"]);
            if (!ReferenceEquals(marked, property))
            {
                editor.Replace(property, marked);
            }
        }
    }

    private static void SetBirthday(VCardEditor editor, ContactBirthday? birthday, bool modern)
    {
        VCardProperty? property = editor.First("BDAY");
        if (birthday is not { } date)
        {
            if (property is not null)
            {
                editor.Remove([property]);
            }

            return;
        }

        bool omitYear = date.Year is null && !modern;
        string value = (date.Year, modern) switch
        {
            (null, true) => string.Create(CultureInfo.InvariantCulture, $"--{date.Month:D2}{date.Day:D2}"),
            (null, false) => string.Create(CultureInfo.InvariantCulture, $"{OmittedYear:D4}-{date.Month:D2}-{date.Day:D2}"),
            (int year, true) => string.Create(CultureInfo.InvariantCulture, $"{year:D4}{date.Month:D2}{date.Day:D2}"),
            (int year, false) => string.Create(CultureInfo.InvariantCulture, $"{year:D4}-{date.Month:D2}-{date.Day:D2}"),
        };
        VCardParameter[] extra = omitYear ? [VCardParameter.Create("X-APPLE-OMIT-YEAR", [OmittedYear.ToString(CultureInfo.InvariantCulture)])] : [];
        if (property is null)
        {
            editor.Add(VCardProperty.Create(null, "BDAY", extra, value));
            return;
        }

        IEnumerable<VCardParameter> kept = property.Parameters.Where(parameter => !parameter.Is("VALUE") && !parameter.Is("X-APPLE-OMIT-YEAR"));
        editor.Replace(property, property.Rebuild([.. kept, .. extra], value));
    }

    /// <summary>解讀 <c>BDAY</c>（見類別的說明）；無法解讀時為 <see langword="null"/>。</summary>
    private static ContactBirthday? ParseBirthday(VCardProperty property, VCardVersion version)
    {
        string text = Text(property, version);
        if (text.StartsWith("--", StringComparison.Ordinal))
        {
            string monthDay = text[2..].Replace("-", string.Empty, StringComparison.Ordinal);
            return monthDay.Length == 4 && TryDate(null, monthDay[..2], monthDay[2..], out ContactBirthday partial) ? partial : null;
        }

        int time = text.IndexOf('T', StringComparison.OrdinalIgnoreCase);
        string date = (time >= 0 ? text[..time] : text).Replace("-", string.Empty, StringComparison.Ordinal);
        if (date.Length != 8 || !int.TryParse(date[..4], NumberStyles.None, CultureInfo.InvariantCulture, out int year))
        {
            return null;
        }

        bool omitted = int.TryParse(property.Parameter("X-APPLE-OMIT-YEAR"), NumberStyles.None, CultureInfo.InvariantCulture, out int omittedYear) && omittedYear == year;
        return TryDate(omitted ? null : year, date[4..6], date[6..], out ContactBirthday full) ? full : null;
    }

    private static bool TryDate(int? year, string month, string day, out ContactBirthday birthday)
    {
        birthday = default;
        if (!int.TryParse(month, NumberStyles.None, CultureInfo.InvariantCulture, out int m)
            || !int.TryParse(day, NumberStyles.None, CultureInfo.InvariantCulture, out int d)
            || !ContactBirthday.IsValid(year, m, d))
        {
            return false;
        }

        birthday = new ContactBirthday(year, m, d);
        return true;
    }
}
