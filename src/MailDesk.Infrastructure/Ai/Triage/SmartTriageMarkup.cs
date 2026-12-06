using System.Globalization;
using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Rendering;

namespace MailDesk.Infrastructure.Ai.Triage;

/// <summary>
/// 結構化標記的讀取：郵件 HTML 中的 schema.org 標記（<c>application/ld+json</c> 的 JSON-LD 與 microdata）。
/// 命中包裹（<c>ParcelDelivery</c>）、收據（<c>Order</c>、<c>Invoice</c>）或訂位（<c>Reservation</c> 與它的子型別）時直接產生卡片，
/// 不需要呼叫模型。與模型無關、確定性的；不認得的型別與屬性忽略。
/// </summary>
/// <remarks>
/// <para>
/// 屬性接受常見的同義詞：承運者是 <c>carrier</c> 或 <c>provider</c>；商家是 <c>merchant</c>、<c>seller</c>、<c>provider</c> 或 <c>broker</c>；
/// 金額是 <c>price</c>、<c>totalPrice</c>、<c>totalPaymentDue</c> 或 <c>acceptedOffer</c> 的價格，加上 <c>priceCurrency</c>；
/// 訂位的時間是 <c>startTime</c>、<c>checkinTime</c>、<c>pickupTime</c>，或預訂對象的 <c>startDate</c>、<c>departureTime</c>。
/// 名稱可以是文字或帶 <c>name</c> 的物件。
/// </para>
/// <para>含時區的時間換成使用者的時區；不含時區的時間視為當地時間。HTML 與 JSON 的大小有上限，超過時不讀。</para>
/// </remarks>
public static class SmartTriageMarkup
{
    /// <summary>讀取的 HTML 最多的字元數；超過時不讀標記（電子報的 HTML 很少這麼大，結構化標記也在開頭附近）。</summary>
    public const int MaxHtmlCharacters = 1_000_000;

    /// <summary>單一 JSON-LD 區塊最多的字元數。</summary>
    public const int MaxJsonCharacters = 100_000;

    private const int MaxDepth = 8;

    private static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 32 };

    /// <summary>從郵件的 HTML 內文讀出卡片；沒有可以辨識的標記時為 <see langword="null"/>。</summary>
    /// <param name="bodies">郵件已解碼的內文部分；只讀 HTML 的部分。</param>
    /// <param name="zone">使用者的時區。</param>
    public static SmartTriageCard? Extract(IReadOnlyList<BodyText> bodies, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(bodies);
        ArgumentNullException.ThrowIfNull(zone);
        foreach (BodyText body in bodies)
        {
            if (body.Format != BodyTextFormat.Html || body.Text.Length > MaxHtmlCharacters)
            {
                continue;
            }

            IHtmlDocument document = MailHtml.Parser.ParseDocument(body.Text);
            foreach (MarkupItem item in Items(document))
            {
                if (ToCard(item, zone) is { IsEmpty: false } card)
                {
                    return card;
                }
            }
        }

        return null;
    }

    /// <summary>文件中的頂層項目：先列 JSON-LD（含 <c>@graph</c> 與陣列），再列 microdata。</summary>
    internal static IEnumerable<MarkupItem> Items(IDocument document)
    {
        foreach (IElement script in document.QuerySelectorAll("script"))
        {
            string type = script.GetAttribute("type") ?? string.Empty;
            if (!type.Trim().Equals("application/ld+json", StringComparison.OrdinalIgnoreCase) || script.TextContent.Length > MaxJsonCharacters)
            {
                continue;
            }

            List<MarkupItem> found = [];
            try
            {
                using var json = JsonDocument.Parse(script.TextContent, JsonOptions);
                CollectJson(json.RootElement, found, 0);
            }
            catch (JsonException)
            {
                // 寄件者的標記不完整：當成沒有標記
            }

            foreach (MarkupItem item in found)
            {
                yield return item;
            }
        }

        foreach (IElement scope in document.QuerySelectorAll("[itemscope]"))
        {
            if (scope.ParentElement?.Closest("[itemscope]") is null)
            {
                yield return FromMicrodata(scope, 0);
            }
        }
    }

    private static void CollectJson(JsonElement element, List<MarkupItem> found, int depth)
    {
        if (depth > MaxDepth)
        {
            return;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in element.EnumerateArray())
            {
                CollectJson(child, found, depth + 1);
            }
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty("@graph", out JsonElement graph))
            {
                CollectJson(graph, found, depth + 1);
            }

            found.Add(FromJson(element, depth));
        }
    }

    private static MarkupItem FromJson(JsonElement element, int depth)
    {
        var item = new MarkupItem();
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.NameEquals("@type"))
            {
                foreach (string type in Strings(property.Value))
                {
                    item.Types.Add(TypeName(type));
                }

                continue;
            }

            if (property.Name.StartsWith('@'))
            {
                continue;
            }

            foreach (object value in JsonValues(property.Value, depth))
            {
                item.Add(property.Name, value);
            }
        }

        return item;
    }

    private static IEnumerable<object> JsonValues(JsonElement value, int depth)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                yield return value.GetString()!;
                break;
            case JsonValueKind.Number:
                yield return value.GetRawText();
                break;
            case JsonValueKind.Object when depth < MaxDepth:
                yield return FromJson(value, depth + 1);
                break;
            case JsonValueKind.Array when depth < MaxDepth:
                foreach (JsonElement child in value.EnumerateArray())
                {
                    foreach (object inner in JsonValues(child, depth + 1))
                    {
                        yield return inner;
                    }
                }

                break;
        }
    }

    private static IEnumerable<string> Strings(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => [value.GetString()!],
        JsonValueKind.Array => value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!),
        _ => [],
    };

    /// <summary>microdata 的項目：屬性是最近的 <c>itemscope</c> 祖先就是這個項目的 <c>itemprop</c> 元素。</summary>
    private static MarkupItem FromMicrodata(IElement scope, int depth)
    {
        var item = new MarkupItem();
        foreach (string type in (scope.GetAttribute("itemtype") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            item.Types.Add(TypeName(type));
        }

        foreach (IElement property in scope.QuerySelectorAll("[itemprop]"))
        {
            if (!ReferenceEquals(property.ParentElement?.Closest("[itemscope]"), scope))
            {
                continue;
            }

            object? value = property.HasAttribute("itemscope")
                ? depth < MaxDepth ? FromMicrodata(property, depth + 1) : null
                : MicrodataValue(property);
            if (value is null)
            {
                continue;
            }

            foreach (string name in (property.GetAttribute("itemprop") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                item.Add(name, value);
            }
        }

        return item;
    }

    private static string? MicrodataValue(IElement element)
    {
        string? value = element.LocalName switch
        {
            "meta" => element.GetAttribute("content"),
            "a" or "link" or "area" => element.GetAttribute("href"),
            "img" or "audio" or "video" or "source" or "embed" or "iframe" => element.GetAttribute("src"),
            "time" => element.GetAttribute("datetime") ?? element.TextContent,
            "data" or "meter" => element.GetAttribute("value"),
            _ => element.GetAttribute("content") ?? element.TextContent,
        };
        return string.IsNullOrWhiteSpace(value) ? null : string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>型別的名稱：去掉 schema.org 的網址前綴（<c>http://schema.org/Order</c> 成為 <c>Order</c>）。</summary>
    private static string TypeName(string type)
    {
        string trimmed = type.Trim();
        int slash = trimmed.LastIndexOfAny(['/', '#', ':']);
        return slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
    }

    private static SmartTriageCard? ToCard(MarkupItem item, TimeZoneInfo zone)
    {
        if (item.Is("ParcelDelivery"))
        {
            return new SmartTriageCard(SmartTriageCardKind.Parcel)
            {
                Carrier = item.Name("carrier", "provider"),
                TrackingNumber = item.Text("trackingNumber"),
                ExpectedDelivery = When(item.Text("expectedArrivalUntil", "expectedArrivalFrom"), zone)?.Date,
            };
        }

        if (item.Is("Order") || item.Is("Invoice"))
        {
            return new SmartTriageCard(SmartTriageCardKind.Receipt)
            {
                Merchant = item.Name("merchant", "seller", "provider", "broker"),
                Amount = Amount(item),
                Date = When(item.Text("orderDate", "dateCreated"), zone)?.Date,
            };
        }

        if (item.Types.FirstOrDefault(type => type.EndsWith("Reservation", StringComparison.Ordinal)) is { } reservation)
        {
            MarkupItem? target = item.Item("reservationFor");
            (DateOnly Date, string? Time)? when = When(
                item.Text("startTime", "checkinTime", "pickupTime") ?? target?.Text("startDate", "departureTime", "startTime"),
                zone);
            return new SmartTriageCard(SmartTriageCardKind.Reservation)
            {
                ReservationType = reservation,
                Date = when?.Date,
                Time = when?.Time,
                Location = Place(item.Item("pickupLocation")) ?? Place(target?.Item("location")) ?? Place(target?.Item("departureAirport"))
                    ?? Place(target?.Item("departureStation")) ?? Place(target) ?? item.Text("pickupLocation", "location"),
            };
        }

        return null;
    }

    private static string? Amount(MarkupItem item)
    {
        foreach (string property in new[] { "totalPaymentDue", "price", "totalPrice", "acceptedOffer" })
        {
            foreach (object value in item.Values(property))
            {
                (string? price, string? currency) = value switch
                {
                    MarkupItem nested => (nested.Text("price", "totalPrice"), nested.Text("priceCurrency") ?? item.Text("priceCurrency")),
                    string text => (text, item.Text("priceCurrency")),
                    _ => (null, null),
                };
                if (!string.IsNullOrWhiteSpace(price))
                {
                    return string.IsNullOrWhiteSpace(currency) || price.Contains(currency, StringComparison.OrdinalIgnoreCase)
                        ? price.Trim()
                        : currency.Trim() + " " + price.Trim();
                }
            }
        }

        return null;
    }

    /// <summary>地點：名稱與地址（文字或 <c>PostalAddress</c>），以逗號相接；都沒有時為 <see langword="null"/>。</summary>
    private static string? Place(MarkupItem? place)
    {
        if (place is null)
        {
            return null;
        }

        string? name = place.Text("name") ?? place.Text("iataCode");
        IReadOnlyList<object> addresses = place.Values("address");
        string? address = (addresses.Count > 0 ? addresses[0] : null) switch
        {
            string text => text,
            MarkupItem postal => string.Join(", ", new[] { postal.Text("streetAddress"), postal.Text("addressLocality") }.Where(part => !string.IsNullOrWhiteSpace(part))),
            _ => null,
        };
        string joined = string.Join(", ", new[] { name, address }.Where(part => !string.IsNullOrWhiteSpace(part)));
        return joined.Length == 0 ? null : joined;
    }

    /// <summary>ISO 8601 的日期或時間：含時區的換成使用者的時區；只有日期時沒有時間。無法解析時為 <see langword="null"/>。</summary>
    private static (DateOnly Date, string? Time)? When(string? text, TimeZoneInfo zone)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string value = text.Trim();
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly dateOnly))
        {
            return (dateOnly, null);
        }

        bool hasZone = value.EndsWith('Z') || (value.Length > 19 && (value[^6] is '+' or '-') && value[^3] == ':');
        if (hasZone && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset withZone))
        {
            DateTimeOffset local = TimeZoneInfo.ConvertTime(withZone, zone);
            return (DateOnly.FromDateTime(local.DateTime), local.ToString("HH:mm", CultureInfo.InvariantCulture));
        }

        if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime wall))
        {
            return (DateOnly.FromDateTime(wall), wall.TimeOfDay == TimeSpan.Zero && !value.Contains('T', StringComparison.Ordinal) ? null : wall.ToString("HH:mm", CultureInfo.InvariantCulture));
        }

        return null;
    }
}

/// <summary>標記中的一個項目：型別與屬性（文字或巢狀的項目）。</summary>
internal sealed class MarkupItem
{
    private readonly Dictionary<string, List<object>> _properties = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Types { get; } = [];

    public void Add(string name, object value)
    {
        if (!_properties.TryGetValue(name, out List<object>? values))
        {
            _properties[name] = values = [];
        }

        values.Add(value);
    }

    public bool Is(string type) => Types.Contains(type, StringComparer.Ordinal);

    public IReadOnlyList<object> Values(string name) => _properties.TryGetValue(name, out List<object>? values) ? values : [];

    /// <summary>第一個有文字值的屬性的文字。</summary>
    public string? Text(params string[] names) =>
        names.SelectMany(Values).OfType<string>().Select(text => text.Trim()).FirstOrDefault(text => text.Length > 0);

    /// <summary>第一個屬性的名稱：文字，或巢狀項目的 <c>name</c>。</summary>
    public string? Name(params string[] names)
    {
        foreach (object value in names.SelectMany(Values))
        {
            string? name = value switch
            {
                string text => text.Trim(),
                MarkupItem nested => nested.Text("name"),
                _ => null,
            };
            if (!string.IsNullOrEmpty(name))
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>第一個巢狀的項目。</summary>
    public MarkupItem? Item(string name) => Values(name).OfType<MarkupItem>().FirstOrDefault();
}
