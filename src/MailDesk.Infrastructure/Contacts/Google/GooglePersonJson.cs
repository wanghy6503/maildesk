using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.Core.Contacts;

namespace MailDesk.Infrastructure.Contacts.Google;

/// <summary>
/// Google People API 的 Person JSON 與聯絡人欄位之間的對應。讀取取每種欄位的主要值在前；寫入只改動變更的欄位，
/// 而且沿用原文中值相同的項目（保留自訂的種類與 MailDesk 不認得的子欄位），其他欄位不送出。
/// </summary>
public static class GooglePersonJson
{
    /// <summary>讀取時要求的欄位（也是讀回的欄位）。<c>metadata</c> 帶有修改需要的來源版本。</summary>
    public const string PersonFields = "names,nicknames,emailAddresses,phoneNumbers,addresses,urls,organizations,birthdays,biographies,memberships,photos,metadata";

    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 64 };

    /// <summary>解析原文；不是 JSON 物件時為 <see langword="null"/>。</summary>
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

    /// <summary>Person 的欄位。</summary>
    public static ContactCard Read(JsonObject person)
    {
        ArgumentNullException.ThrowIfNull(person);
        JsonObject? name = Primary(person, "names").FirstOrDefault();
        JsonObject? organization = Primary(person, "organizations").FirstOrDefault();
        return new ContactCard
        {
            DisplayName = Text(name, "unstructuredName") ?? Text(name, "displayName") ?? string.Empty,
            Name = new ContactName
            {
                Prefix = Text(name, "honorificPrefix") ?? string.Empty,
                Given = Text(name, "givenName") ?? string.Empty,
                Middle = Text(name, "middleName") ?? string.Empty,
                Family = Text(name, "familyName") ?? string.Empty,
                Suffix = Text(name, "honorificSuffix") ?? string.Empty,
            },
            Nickname = Text(Primary(person, "nicknames").FirstOrDefault(), "value") ?? string.Empty,
            Emails = [.. Primary(person, "emailAddresses").Select(item => new ContactEmail(Text(item, "value") ?? string.Empty, EmailKind(Text(item, "type"))))],
            Phones = [.. Primary(person, "phoneNumbers").Select(item => new ContactPhone(Text(item, "value") ?? string.Empty, PhoneKind(Text(item, "type"))))],
            Addresses = [.. Primary(person, "addresses").Select(item => new ContactPostalAddress
            {
                Street = Text(item, "streetAddress") ?? string.Empty,
                City = Text(item, "city") ?? string.Empty,
                Region = Text(item, "region") ?? string.Empty,
                PostalCode = Text(item, "postalCode") ?? string.Empty,
                Country = Text(item, "country") ?? string.Empty,
                Kind = AddressKind(Text(item, "type")),
            })],
            Urls = [.. Primary(person, "urls").Select(item => Text(item, "value") ?? string.Empty)],
            Organization = Text(organization, "name") ?? string.Empty,
            Department = Text(organization, "department") ?? string.Empty,
            JobTitle = Text(organization, "title") ?? string.Empty,
            Birthday = Birthday(Primary(person, "birthdays").FirstOrDefault()),
            Note = Text(Primary(person, "biographies").FirstOrDefault(), "value") ?? string.Empty,
            HasPhoto = Primary(person, "photos").Any(photo => photo["default"]?.GetValueKind() != JsonValueKind.True),
        }.Normalize();
    }

    /// <summary>新聯絡人的 Person：每個有值的欄位。</summary>
    public static JsonObject Create(ContactCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var person = new JsonObject();
        foreach ((string field, JsonArray values) in Fields(null, card.Normalize(), ContactCardFields.All))
        {
            if (values.Count > 0)
            {
                person[field] = values;
            }
        }

        return person;
    }

    /// <summary>
    /// 修改的本文與 <c>updatePersonFields</c>：只含 <paramref name="before"/> 與 <paramref name="after"/> 不同的欄位，帶原文的
    /// <c>resourceName</c>、<c>etag</c> 與 <c>metadata</c>（來源的版本）。沒有任何變更時欄位清單是空的。
    /// </summary>
    public static (JsonObject Body, IReadOnlyList<string> Fields) Update(JsonObject raw, ContactCard before, ContactCard after)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var body = new JsonObject
        {
            ["resourceName"] = raw["resourceName"]?.DeepClone(),
            ["etag"] = raw["etag"]?.DeepClone(),
            ["metadata"] = raw["metadata"]?.DeepClone(),
        };
        var fields = new List<string>();
        foreach ((string field, JsonArray values) in Fields(raw, after.Normalize(), before.Normalize().ChangedFields(after.Normalize())))
        {
            body[field] = values;
            fields.Add(field);
        }

        return (body, fields);
    }

    /// <summary>
    /// 變更的欄位對應到 Person 的欄位與新的值。原文中值相同的項目沿用（去掉伺服器產生的子欄位），種類只在對應的種類改變時改寫。
    /// </summary>
    private static IEnumerable<(string Field, JsonArray Values)> Fields(JsonObject? raw, ContactCard card, ContactCardFields changed)
    {
        if ((changed & (ContactCardFields.DisplayName | ContactCardFields.Name)) != 0)
        {
            JsonObject name = Reuse(First(raw, "names")) ?? [];
            foreach (string output in new[] { "displayName", "displayNameLastFirst" })
            {
                name.Remove(output);
            }

            Set(name, "unstructuredName", card.DisplayName);
            Set(name, "honorificPrefix", card.Name.Prefix);
            Set(name, "givenName", card.Name.Given);
            Set(name, "middleName", card.Name.Middle);
            Set(name, "familyName", card.Name.Family);
            Set(name, "honorificSuffix", card.Name.Suffix);
            yield return ("names", name.Count == 0 ? [] : [name]);
        }

        if ((changed & ContactCardFields.Nickname) != 0)
        {
            yield return ("nicknames", card.Nickname.Length == 0 ? [] : [Value(raw, "nicknames", card.Nickname)]);
        }

        if ((changed & ContactCardFields.Emails) != 0)
        {
            yield return ("emailAddresses", [.. card.Emails.Select(email => Typed(Value(raw, "emailAddresses", email.Address), EmailKind, email.Kind, EmailType(email.Kind)))]);
        }

        if ((changed & ContactCardFields.Phones) != 0)
        {
            yield return ("phoneNumbers", [.. card.Phones.Select(phone => Typed(Value(raw, "phoneNumbers", phone.Number), PhoneKind, phone.Kind, PhoneType(phone.Kind)))]);
        }

        if ((changed & ContactCardFields.Addresses) != 0)
        {
            yield return ("addresses", [.. card.Addresses.Select(address => Address(raw, address))]);
        }

        if ((changed & ContactCardFields.Urls) != 0)
        {
            yield return ("urls", [.. card.Urls.Select(url => (JsonNode)Value(raw, "urls", url))]);
        }

        if ((changed & (ContactCardFields.Organization | ContactCardFields.Department | ContactCardFields.JobTitle)) != 0)
        {
            JsonObject organization = Reuse(First(raw, "organizations")) ?? [];
            Set(organization, "name", card.Organization);
            Set(organization, "department", card.Department);
            Set(organization, "title", card.JobTitle);
            bool empty = card.Organization.Length == 0 && card.Department.Length == 0 && card.JobTitle.Length == 0;

            // 第一個以外的組織（例如以前的公司）原樣保留
            JsonArray organizations = [.. Rest(raw, "organizations")];
            if (!empty)
            {
                organizations.Insert(0, organization);
            }

            yield return ("organizations", organizations);
        }

        if ((changed & ContactCardFields.Birthday) != 0)
        {
            yield return ("birthdays", card.Birthday is { } birthday ? [BirthdayJson(birthday)] : []);
        }

        if ((changed & ContactCardFields.Note) != 0)
        {
            yield return ("biographies", card.Note.Length == 0 ? [] : [new JsonObject { ["value"] = card.Note, ["contentType"] = "TEXT_PLAIN" }]);
        }
    }

    private static JsonObject Address(JsonObject? raw, ContactPostalAddress address)
    {
        JsonObject item = Reuse(Items(raw, "addresses").FirstOrDefault(existing =>
            Text(existing, "streetAddress") == NullIfEmpty(address.Street) && Text(existing, "city") == NullIfEmpty(address.City)
            && Text(existing, "region") == NullIfEmpty(address.Region) && Text(existing, "postalCode") == NullIfEmpty(address.PostalCode)
            && Text(existing, "country") == NullIfEmpty(address.Country))) ?? [];

        // 結構化的部分改變時，伺服器依它重新組成顯示的地址
        item.Remove("formattedValue");
        Set(item, "streetAddress", address.Street);
        Set(item, "city", address.City);
        Set(item, "region", address.Region);
        Set(item, "postalCode", address.PostalCode);
        Set(item, "country", address.Country);
        return Typed(item, AddressKind, address.Kind, AddressType(address.Kind));
    }

    /// <summary>原文中 <paramref name="field"/> 有相同值的項目（沿用），沒有時是新的項目。</summary>
    private static JsonObject Value(JsonObject? raw, string field, string value) =>
        Reuse(Items(raw, field).FirstOrDefault(item => Text(item, "value") == value)) ?? new JsonObject { ["value"] = value };

    /// <summary>沿用的項目只在種類改變時改寫種類，自訂的種類因此保留。</summary>
    private static JsonObject Typed<TKind>(JsonObject item, Func<string?, TKind> read, TKind kind, string type)
        where TKind : struct, Enum
    {
        if (!EqualityComparer<TKind>.Default.Equals(read(Text(item, "type")), kind) || item["type"] is null)
        {
            item["type"] = type;
        }

        return item;
    }

    /// <summary>沿用原文的一個項目：複製並去掉伺服器產生、不能寫入的子欄位。</summary>
    private static JsonObject? Reuse(JsonObject? item)
    {
        if (item?.DeepClone() is not JsonObject copy)
        {
            return null;
        }

        foreach (string output in new[] { "metadata", "formattedType", "canonicalForm" })
        {
            copy.Remove(output);
        }

        return copy;
    }

    private static void Set(JsonObject item, string name, string value)
    {
        if (value.Length == 0)
        {
            item.Remove(name);
        }
        else
        {
            item[name] = value;
        }
    }

    private static JsonObject BirthdayJson(ContactBirthday birthday)
    {
        var date = new JsonObject { ["month"] = birthday.Month, ["day"] = birthday.Day };
        if (birthday.Year is { } year)
        {
            date["year"] = year;
        }

        return new JsonObject { ["date"] = date };
    }

    private static ContactBirthday? Birthday(JsonObject? birthday)
    {
        if (birthday?["date"] is not JsonObject date)
        {
            return null;
        }

        int year = Number(date, "year");
        int month = Number(date, "month");
        int day = Number(date, "day");
        int? fullYear = year is >= 1 and <= 9999 ? year : null;
        return ContactBirthday.IsValid(fullYear, month, day) ? new ContactBirthday(fullYear, month, day) : null;
    }

    private static int Number(JsonObject item, string name) =>
        item[name] is JsonValue value && value.TryGetValue(out int number) ? number : 0;

    /// <summary>一種欄位的項目，主要的（<c>metadata.primary</c>）在前，其他依原文的順序。</summary>
    private static IEnumerable<JsonObject> Primary(JsonObject person, string field) =>
        Items(person, field).OrderBy(item => item["metadata"]?["primary"]?.GetValueKind() == JsonValueKind.True ? 0 : 1);

    private static IEnumerable<JsonObject> Items(JsonObject? person, string field) =>
        person?[field] is JsonArray array ? array.OfType<JsonObject>() : [];

    private static JsonObject? First(JsonObject? person, string field) => person is null ? null : Primary(person, field).FirstOrDefault();

    private static IEnumerable<JsonNode> Rest(JsonObject? person, string field) =>
        person is null ? [] : Primary(person, field).Skip(1).Select(item => (JsonNode)Reuse(item)!);

    private static string? Text(JsonObject? item, string name) =>
        item?[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private static ContactEmailKind EmailKind(string? type) => type?.ToLowerInvariant() switch
    {
        "home" => ContactEmailKind.Home,
        "work" => ContactEmailKind.Work,
        _ => ContactEmailKind.Other,
    };

    private static string EmailType(ContactEmailKind kind) => kind switch
    {
        ContactEmailKind.Home => "home",
        ContactEmailKind.Work => "work",
        _ => "other",
    };

    private static ContactPhoneKind PhoneKind(string? type) => type?.ToLowerInvariant() switch
    {
        "mobile" or "workmobile" => ContactPhoneKind.Mobile,
        "home" => ContactPhoneKind.Home,
        "work" or "main" => ContactPhoneKind.Work,
        "homefax" or "workfax" or "otherfax" => ContactPhoneKind.Fax,
        "pager" or "workpager" => ContactPhoneKind.Pager,
        _ => ContactPhoneKind.Other,
    };

    private static string PhoneType(ContactPhoneKind kind) => kind switch
    {
        ContactPhoneKind.Mobile => "mobile",
        ContactPhoneKind.Home => "home",
        ContactPhoneKind.Work => "work",
        ContactPhoneKind.Fax => "otherFax",
        ContactPhoneKind.Pager => "pager",
        _ => "other",
    };

    private static ContactAddressKind AddressKind(string? type) => type?.ToLowerInvariant() switch
    {
        "home" => ContactAddressKind.Home,
        "work" => ContactAddressKind.Work,
        _ => ContactAddressKind.Other,
    };

    private static string AddressType(ContactAddressKind kind) => kind switch
    {
        ContactAddressKind.Home => "home",
        ContactAddressKind.Work => "work",
        _ => "other",
    };
}
