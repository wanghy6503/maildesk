using System.Text.Json;
using System.Text.Json.Serialization;
using MailDesk.Core.Contacts;

namespace MailDesk.Infrastructure.Contacts.Storage;

/// <summary>
/// 聯絡人欄位、能力描述與帳號設定中通訊錄區段在資料庫中的 JSON。屬性名稱是小駝峰、種類是小寫的列舉名稱，
/// 空白的值與預設值不寫出；讀取時缺少的屬性取預設值，不認得的屬性略過（較新的版本加入的欄位不會讓舊的資料無法讀取）。
/// </summary>
/// <remarks>
/// 欄位的形式：<c>{ "displayName", "name": { "prefix", "given", "middle", "family", "suffix" }, "nickname",
/// "emails": [{ "address", "kind" }], "phones": [{ "number", "kind" }], "addresses": [{ "street", "city", "region", "postalCode", "country", "kind" }],
/// "urls": [], "organization", "department", "jobTitle", "birthday": { "year", "month", "day" }, "note", "hasPhoto" }</c>。
/// 移轉之前的手動聯絡人在移轉時以同樣的形式寫入（位址與電話的種類是 <c>other</c>）。
/// </remarks>
internal static class ContactJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    /// <summary>欄位的 JSON（先正規化）。</summary>
    public static string Write(ContactCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        ContactCard c = card.Normalize();
        var document = new CardDocument
        {
            DisplayName = Empty(c.DisplayName),
            Name = c.Name.IsEmpty ? null : new NameDocument
            {
                Prefix = Empty(c.Name.Prefix),
                Given = Empty(c.Name.Given),
                Middle = Empty(c.Name.Middle),
                Family = Empty(c.Name.Family),
                Suffix = Empty(c.Name.Suffix),
            },
            Nickname = Empty(c.Nickname),
            Emails = c.Emails.Count == 0 ? null : [.. c.Emails.Select(email => new EmailDocument { Address = email.Address, Kind = email.Kind })],
            Phones = c.Phones.Count == 0 ? null : [.. c.Phones.Select(phone => new PhoneDocument { Number = phone.Number, Kind = phone.Kind })],
            Addresses = c.Addresses.Count == 0 ? null :
            [
                .. c.Addresses.Select(address => new AddressDocument
                {
                    Street = Empty(address.Street),
                    City = Empty(address.City),
                    Region = Empty(address.Region),
                    PostalCode = Empty(address.PostalCode),
                    Country = Empty(address.Country),
                    Kind = address.Kind,
                }),
            ],
            Urls = c.Urls.Count == 0 ? null : [.. c.Urls],
            Organization = Empty(c.Organization),
            Department = Empty(c.Department),
            JobTitle = Empty(c.JobTitle),
            Birthday = c.Birthday is { } birthday ? new BirthdayDocument { Year = birthday.Year, Month = birthday.Month, Day = birthday.Day } : null,
            Note = Empty(c.Note),
            HasPhoto = c.HasPhoto,
        };
        return JsonSerializer.Serialize(document, Options);
    }

    /// <summary>讀取欄位（正規化的形式）。</summary>
    /// <exception cref="JsonException">不是合法的欄位 JSON。</exception>
    public static ContactCard ReadCard(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        CardDocument document = JsonSerializer.Deserialize<CardDocument>(json, Options) ?? throw new JsonException("The contact fields are null.");
        return new ContactCard
        {
            DisplayName = document.DisplayName ?? string.Empty,
            Name = document.Name is { } name
                ? new ContactName
                {
                    Prefix = name.Prefix ?? string.Empty,
                    Given = name.Given ?? string.Empty,
                    Middle = name.Middle ?? string.Empty,
                    Family = name.Family ?? string.Empty,
                    Suffix = name.Suffix ?? string.Empty,
                }
                : ContactName.Empty,
            Nickname = document.Nickname ?? string.Empty,
            Emails = [.. (document.Emails ?? []).Select(email => new ContactEmail(email.Address ?? string.Empty, email.Kind))],
            Phones = [.. (document.Phones ?? []).Select(phone => new ContactPhone(phone.Number ?? string.Empty, phone.Kind))],
            Addresses =
            [
                .. (document.Addresses ?? []).Select(address => new ContactPostalAddress
                {
                    Street = address.Street ?? string.Empty,
                    City = address.City ?? string.Empty,
                    Region = address.Region ?? string.Empty,
                    PostalCode = address.PostalCode ?? string.Empty,
                    Country = address.Country ?? string.Empty,
                    Kind = address.Kind,
                }),
            ],
            Urls = [.. (document.Urls ?? []).Select(url => url ?? string.Empty)],
            Organization = document.Organization ?? string.Empty,
            Department = document.Department ?? string.Empty,
            JobTitle = document.JobTitle ?? string.Empty,
            Birthday = document.Birthday is { } b && ContactBirthday.IsValid(b.Year, b.Month, b.Day) ? new ContactBirthday(b.Year, b.Month, b.Day) : null,
            Note = document.Note ?? string.Empty,
            HasPhoto = document.HasPhoto,
        }.Normalize();
    }

    /// <summary>欄位旗標的 JSON：欄位名稱的陣列（與 <see cref="ContactCardFields"/> 的成員名稱相同，小駝峰）。</summary>
    public static string[] FieldNames(ContactCardFields fields) =>
        [.. Enum.GetValues<ContactCardFields>()
            .Where(field => field is not ContactCardFields.None and not ContactCardFields.All && (fields & field) == field)
            .Select(field => JsonNamingPolicy.CamelCase.ConvertName(field.ToString()))];

    /// <summary>以欄位名稱的陣列讀回旗標；不認得的名稱略過。</summary>
    public static ContactCardFields Fields(IEnumerable<string>? names)
    {
        ContactCardFields fields = ContactCardFields.None;
        foreach (string name in names ?? [])
        {
            if (Enum.TryParse(name, ignoreCase: true, out ContactCardFields field) && field is not ContactCardFields.All)
            {
                fields |= field;
            }
        }

        return fields;
    }

    /// <summary>能力描述的 JSON。</summary>
    public static string Write(AddressBookCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        return JsonSerializer.Serialize(
            new CapabilitiesDocument
            {
                ReadOnly = !capabilities.CanWrite,
                Groups = capabilities.Groups,
                Limits = capabilities.Limits.Count == 0 ? null :
                [
                    .. capabilities.Limits.Select(limit => new LimitDocument { Fields = FieldNames(limit.Field), Maximum = limit.Maximum, Kind = limit.Kind }),
                ],
                Unsupported = capabilities.Unsupported == ContactCardFields.None ? null : FieldNames(capabilities.Unsupported),
                NewCardVersion = capabilities.NewCardVersion,
                IncrementalSync = capabilities.IncrementalSync,
            },
            Options);
    }

    /// <summary>讀取能力描述；無法解讀時是唯讀、沒有群組（最保守的能力）。</summary>
    public static AddressBookCapabilities ReadCapabilities(string json)
    {
        try
        {
            CapabilitiesDocument document = JsonSerializer.Deserialize<CapabilitiesDocument>(json, Options) ?? new CapabilitiesDocument();
            return new AddressBookCapabilities
            {
                CanWrite = !document.ReadOnly,
                Groups = document.Groups,
                Limits =
                [
                    .. (document.Limits ?? []).Select(limit => new ContactFieldLimit(Fields(limit.Fields), limit.Maximum) { Kind = limit.Kind })
                        .Where(limit => limit.Field != ContactCardFields.None && limit.Maximum >= 0),
                ],
                Unsupported = Fields(document.Unsupported),
                NewCardVersion = document.NewCardVersion,
                IncrementalSync = document.IncrementalSync,
            };
        }
        catch (JsonException)
        {
            return new AddressBookCapabilities { CanWrite = false, Groups = ContactGroupForm.None };
        }
    }

    /// <summary>帳號設定中通訊錄區段的 JSON。</summary>
    public static string Write(ContactSyncSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return JsonSerializer.Serialize(
            new SettingsDocument
            {
                Enabled = settings.Enabled,
                ServiceUrl = settings.ServiceUrl?.AbsoluteUri,
                UserUrl = settings.UserUrl?.AbsoluteUri,
                ConfirmedHost = settings.ConfirmedHost,
                GrantedScopes = settings.GrantedScopes.Count == 0 ? null : [.. settings.GrantedScopes],
            },
            Options);
    }

    /// <summary>
    /// 讀取通訊錄區段；NULL 是從未開啟過。無法解讀時視為關閉（只是同步的開關，以關閉代替不會造成資料遺失或連線方式的改變）。
    /// 網址不是絕對的 https 網址時不使用。
    /// </summary>
    public static ContactSyncSettings ReadSettings(string? json)
    {
        if (json is null)
        {
            return ContactSyncSettings.Off;
        }

        try
        {
            SettingsDocument document = JsonSerializer.Deserialize<SettingsDocument>(json, Options) ?? new SettingsDocument();
            return new ContactSyncSettings
            {
                Enabled = document.Enabled,
                ServiceUrl = HttpsUri(document.ServiceUrl),
                UserUrl = HttpsUri(document.UserUrl),
                ConfirmedHost = string.IsNullOrWhiteSpace(document.ConfirmedHost) ? null : document.ConfirmedHost,
                GrantedScopes = [.. (document.GrantedScopes ?? []).Where(scope => !string.IsNullOrWhiteSpace(scope))],
            };
        }
        catch (JsonException)
        {
            return ContactSyncSettings.Off;
        }
    }

    /// <summary>任意的物件以同樣的 JSON 選項序列化（待送出變更的內容）。</summary>
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>以同樣的 JSON 選項讀取。</summary>
    /// <exception cref="JsonException">不是合法的 JSON。</exception>
    public static T Deserialize<T>(string json)
        where T : new() =>
        JsonSerializer.Deserialize<T>(json, Options) ?? new T();

    private static Uri? HttpsUri(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;

    private static string? Empty(string value) => value.Length == 0 ? null : value;

    private sealed class CardDocument
    {
        public string? DisplayName { get; set; }

        public NameDocument? Name { get; set; }

        public string? Nickname { get; set; }

        public List<EmailDocument>? Emails { get; set; }

        public List<PhoneDocument>? Phones { get; set; }

        public List<AddressDocument>? Addresses { get; set; }

        public List<string?>? Urls { get; set; }

        public string? Organization { get; set; }

        public string? Department { get; set; }

        public string? JobTitle { get; set; }

        public BirthdayDocument? Birthday { get; set; }

        public string? Note { get; set; }

        public bool HasPhoto { get; set; }
    }

    private sealed class NameDocument
    {
        public string? Prefix { get; set; }

        public string? Given { get; set; }

        public string? Middle { get; set; }

        public string? Family { get; set; }

        public string? Suffix { get; set; }
    }

    private sealed class EmailDocument
    {
        public string? Address { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public ContactEmailKind Kind { get; set; }
    }

    private sealed class PhoneDocument
    {
        public string? Number { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public ContactPhoneKind Kind { get; set; }
    }

    private sealed class AddressDocument
    {
        public string? Street { get; set; }

        public string? City { get; set; }

        public string? Region { get; set; }

        public string? PostalCode { get; set; }

        public string? Country { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public ContactAddressKind Kind { get; set; }
    }

    private sealed class BirthdayDocument
    {
        public int? Year { get; set; }

        public int Month { get; set; }

        public int Day { get; set; }
    }

    private sealed class CapabilitiesDocument
    {
        public bool ReadOnly { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public ContactGroupForm Groups { get; set; }

        public List<LimitDocument>? Limits { get; set; }

        public string[]? Unsupported { get; set; }

        public string? NewCardVersion { get; set; }

        public bool IncrementalSync { get; set; }
    }

    private sealed class LimitDocument
    {
        public string[]? Fields { get; set; }

        public int Maximum { get; set; }

        public string? Kind { get; set; }
    }

    private sealed class SettingsDocument
    {
        public bool Enabled { get; set; }

        public string? ServiceUrl { get; set; }

        public string? UserUrl { get; set; }

        public string? ConfirmedHost { get; set; }

        public string[]? GrantedScopes { get; set; }
    }
}
