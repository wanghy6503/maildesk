using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.Core.Contacts;

namespace MailDesk.Infrastructure.Contacts.MicrosoftGraph;

/// <summary>
/// Microsoft Graph 的 Contact JSON 與聯絡人欄位之間的對應。Graph 的欄位是固定的位置：電子郵件位址 3 個（沒有種類）、公司電話、住家電話、
/// 一個行動電話、住家／公司／其他地址各一個、一個網址；傳真、呼叫器與其他電話沒有位置。修改只送變更的屬性（PATCH），
/// 加上顯示名稱：Graph 在其他屬性改變時可能重新產生顯示名稱，帶上目前的值才會保留。
/// </summary>
public static class GraphContactJson
{
    /// <summary>讀取時選取的屬性。</summary>
    public const string Select =
        "displayName,givenName,middleName,surname,title,generation,nickName,emailAddresses,mobilePhone,businessPhones,homePhones,"
        + "homeAddress,businessAddress,otherAddress,businessHomePage,companyName,department,jobTitle,birthday,personalNotes,parentFolderId,changeKey";

    /// <summary>沒有年份的生日在 Outlook 中以這個年份保存。</summary>
    private const int NoYear = 1604;

    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 64 };

    /// <summary>能力描述中的數量上限：每個種類一個位置的欄位，以及沒有位置的電話種類（上限 0）。</summary>
    public static IReadOnlyList<ContactFieldLimit> Limits { get; } =
    [
        new(ContactCardFields.Emails, 3),
        new(ContactCardFields.Phones, 2) { Kind = nameof(ContactPhoneKind.Work) },
        new(ContactCardFields.Phones, 2) { Kind = nameof(ContactPhoneKind.Home) },
        new(ContactCardFields.Phones, 1) { Kind = nameof(ContactPhoneKind.Mobile) },
        new(ContactCardFields.Phones, 0) { Kind = nameof(ContactPhoneKind.Fax) },
        new(ContactCardFields.Phones, 0) { Kind = nameof(ContactPhoneKind.Pager) },
        new(ContactCardFields.Phones, 0) { Kind = nameof(ContactPhoneKind.Other) },
        new(ContactCardFields.Addresses, 1) { Kind = nameof(ContactAddressKind.Home) },
        new(ContactCardFields.Addresses, 1) { Kind = nameof(ContactAddressKind.Work) },
        new(ContactCardFields.Addresses, 1) { Kind = nameof(ContactAddressKind.Other) },
        new(ContactCardFields.Urls, 1),
    ];

    public static JsonObject? Parse(string? content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(content, documentOptions: Options) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static ContactCard Read(JsonObject contact)
    {
        ArgumentNullException.ThrowIfNull(contact);
        var phones = new List<ContactPhone>();
        if (Text(contact, "mobilePhone") is { Length: > 0 } mobile)
        {
            phones.Add(new ContactPhone(mobile, ContactPhoneKind.Mobile));
        }

        phones.AddRange(Strings(contact, "businessPhones").Select(number => new ContactPhone(number, ContactPhoneKind.Work)));
        phones.AddRange(Strings(contact, "homePhones").Select(number => new ContactPhone(number, ContactPhoneKind.Home)));
        return new ContactCard
        {
            DisplayName = Text(contact, "displayName") ?? string.Empty,
            Name = new ContactName
            {
                Prefix = Text(contact, "title") ?? string.Empty,
                Given = Text(contact, "givenName") ?? string.Empty,
                Middle = Text(contact, "middleName") ?? string.Empty,
                Family = Text(contact, "surname") ?? string.Empty,
                Suffix = Text(contact, "generation") ?? string.Empty,
            },
            Nickname = Text(contact, "nickName") ?? string.Empty,
            Emails = [.. Objects(contact, "emailAddresses").Select(email => new ContactEmail(Text(email, "address") ?? string.Empty))],
            Phones = phones,
            Addresses = [.. new[] { ("homeAddress", ContactAddressKind.Home), ("businessAddress", ContactAddressKind.Work), ("otherAddress", ContactAddressKind.Other) }
                .Select(pair => contact[pair.Item1] is JsonObject address ? Address(address, pair.Item2) : null)
                .OfType<ContactPostalAddress>()],
            Urls = Text(contact, "businessHomePage") is { Length: > 0 } url ? [url] : [],
            Organization = Text(contact, "companyName") ?? string.Empty,
            Department = Text(contact, "department") ?? string.Empty,
            JobTitle = Text(contact, "jobTitle") ?? string.Empty,
            Birthday = Birthday(Text(contact, "birthday")),
            Note = Text(contact, "personalNotes") ?? string.Empty,
        }.Normalize();
    }

    /// <summary>新聯絡人的本文：每個有值的屬性。</summary>
    public static JsonObject Create(ContactCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var contact = new JsonObject();
        foreach ((string name, JsonNode? value) in Properties(null, card.Normalize(), ContactCardFields.All))
        {
            if (value is not null && !(value is JsonArray { Count: 0 }) && !(value is JsonObject { Count: 0 }))
            {
                contact[name] = value;
            }
        }

        return contact;
    }

    /// <summary>修改的本文：只含變更的欄位對應的屬性（加上顯示名稱）；沒有任何變更時為 <see langword="null"/>。</summary>
    public static JsonObject? Update(JsonObject raw, ContactCard before, ContactCard after)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ContactCard target = after.Normalize();
        ContactCardFields changed = before.Normalize().ChangedFields(target) & ~ContactCardFields.Photo;
        if (changed == ContactCardFields.None)
        {
            return null;
        }

        var body = new JsonObject();
        foreach ((string name, JsonNode? value) in Properties(raw, target, changed | ContactCardFields.DisplayName))
        {
            body[name] = value;
        }

        return body;
    }

    private static IEnumerable<(string Name, JsonNode? Value)> Properties(JsonObject? raw, ContactCard card, ContactCardFields changed)
    {
        if ((changed & ContactCardFields.DisplayName) != 0)
        {
            yield return ("displayName", OrNull(card.DisplayName));
        }

        if ((changed & ContactCardFields.Name) != 0)
        {
            yield return ("title", OrNull(card.Name.Prefix));
            yield return ("givenName", OrNull(card.Name.Given));
            yield return ("middleName", OrNull(card.Name.Middle));
            yield return ("surname", OrNull(card.Name.Family));
            yield return ("generation", OrNull(card.Name.Suffix));
        }

        if ((changed & ContactCardFields.Nickname) != 0)
        {
            yield return ("nickName", OrNull(card.Nickname));
        }

        if ((changed & ContactCardFields.Emails) != 0)
        {
            // 位址相同的項目沿用原文的名稱
            yield return ("emailAddresses", new JsonArray([.. card.Emails.Take(3).Select(email =>
            {
                var item = new JsonObject { ["address"] = email.Address };
                if (raw is not null && Objects(raw, "emailAddresses").FirstOrDefault(existing => Text(existing, "address") == email.Address) is { } existing && Text(existing, "name") is { } name)
                {
                    item["name"] = name;
                }

                return (JsonNode)item;
            })]));
        }

        if ((changed & ContactCardFields.Phones) != 0)
        {
            yield return ("mobilePhone", OrNull(card.Phones.FirstOrDefault(phone => phone.Kind == ContactPhoneKind.Mobile)?.Number ?? string.Empty));
            yield return ("businessPhones", Numbers(card, ContactPhoneKind.Work));
            yield return ("homePhones", Numbers(card, ContactPhoneKind.Home));
        }

        if ((changed & ContactCardFields.Addresses) != 0)
        {
            yield return ("homeAddress", AddressJson(card, ContactAddressKind.Home));
            yield return ("businessAddress", AddressJson(card, ContactAddressKind.Work));
            yield return ("otherAddress", AddressJson(card, ContactAddressKind.Other));
        }

        if ((changed & ContactCardFields.Urls) != 0)
        {
            yield return ("businessHomePage", OrNull(card.Urls.Count > 0 ? card.Urls[0] : string.Empty));
        }

        if ((changed & ContactCardFields.Organization) != 0)
        {
            yield return ("companyName", OrNull(card.Organization));
        }

        if ((changed & ContactCardFields.Department) != 0)
        {
            yield return ("department", OrNull(card.Department));
        }

        if ((changed & ContactCardFields.JobTitle) != 0)
        {
            yield return ("jobTitle", OrNull(card.JobTitle));
        }

        if ((changed & ContactCardFields.Birthday) != 0)
        {
            yield return ("birthday", card.Birthday is { } birthday
                ? JsonValue.Create(string.Create(CultureInfo.InvariantCulture, $"{birthday.Year ?? NoYear:D4}-{birthday.Month:D2}-{birthday.Day:D2}T00:00:00Z"))
                : null);
        }

        if ((changed & ContactCardFields.Note) != 0)
        {
            yield return ("personalNotes", OrNull(card.Note));
        }
    }

    private static JsonArray Numbers(ContactCard card, ContactPhoneKind kind) =>
        [.. card.Phones.Where(phone => phone.Kind == kind).Take(2).Select(phone => (JsonNode)JsonValue.Create(phone.Number))];

    /// <summary>結構化的地址必須整組送出；沒有這個種類的地址時送出空的一組（清除）。</summary>
    private static JsonObject AddressJson(ContactCard card, ContactAddressKind kind)
    {
        ContactPostalAddress? address = card.Addresses.FirstOrDefault(item => item.Kind == kind);
        return address is null
            ? []
            : new JsonObject
            {
                ["street"] = address.Street,
                ["city"] = address.City,
                ["state"] = address.Region,
                ["postalCode"] = address.PostalCode,
                ["countryOrRegion"] = address.Country,
            };
    }

    private static ContactPostalAddress? Address(JsonObject address, ContactAddressKind kind)
    {
        var parsed = new ContactPostalAddress
        {
            Street = Text(address, "street") ?? string.Empty,
            City = Text(address, "city") ?? string.Empty,
            Region = Text(address, "state") ?? string.Empty,
            PostalCode = Text(address, "postalCode") ?? string.Empty,
            Country = Text(address, "countryOrRegion") ?? string.Empty,
            Kind = kind,
        };
        return parsed.IsEmpty ? null : parsed;
    }

    private static ContactBirthday? Birthday(string? value)
    {
        if (value is null || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset date))
        {
            return null;
        }

        int? year = date.Year == NoYear ? null : date.Year;
        return ContactBirthday.IsValid(year, date.Month, date.Day) ? new ContactBirthday(year, date.Month, date.Day) : null;
    }

    private static JsonValue? OrNull(string value) => value.Length == 0 ? null : JsonValue.Create(value);

    private static string? Text(JsonObject item, string name) => item[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static IEnumerable<JsonObject> Objects(JsonObject item, string name) => item[name] is JsonArray array ? array.OfType<JsonObject>() : [];

    private static IEnumerable<string> Strings(JsonObject item, string name) =>
        item[name] is JsonArray array ? array.OfType<JsonValue>().Select(value => value.TryGetValue(out string? text) ? text : null).OfType<string>() : [];
}
