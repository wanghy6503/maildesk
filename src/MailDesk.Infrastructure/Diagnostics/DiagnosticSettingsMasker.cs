using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Logging;

namespace MailDesk.Infrastructure.Diagnostics;

/// <summary>
/// 把設定檔改寫成可以放進診斷匯出的內容：位址、網域與使用者輸入的詞的清單只留下數量，機密的參照、網址與提示詞遮罩，
/// 其他值（開關、列舉、數字、識別碼、版面的尺寸）照原樣。
/// </summary>
/// <remarks>
/// <para>已知的區段逐欄位處理；另外對所有區段（包含之後新增、這裡還不認得的區段）套用一般的規則，所以新的區段不會因為沒有登記而外洩：</para>
/// <list type="bullet">
/// <item>名稱以 key、token、secret、password、credential 結尾的欄位（例如 <c>apiKey</c>、<c>tokenSecret</c>）的文字值遮罩。</item>
/// <item>任何形狀像機密參照（32 個小寫十六進位字元）、電子郵件位址、網址或網域的文字值遮罩。</item>
/// <item>含有被遮罩的文字的清單整個換成數量；鍵像位址或網域的物件也整個換成數量。</item>
/// <item>其餘的文字再經過日誌的遮罩器（例如夾在文字中的權杖）。</item>
/// </list>
/// </remarks>
public static partial class DiagnosticSettingsMasker
{
    /// <summary>以數量代替清單時的屬性名稱：<c>{ "count": 3 }</c>。</summary>
    public const string CountProperty = "count";

    private const string SectionsProperty = "sections";

    /// <summary>不論內容一律以數量代替的清單：區段名稱與欄位名稱（設定檔中的 camelCase）。</summary>
    private static readonly (string Section, string Property)[] CountedLists =
    [
        ("remoteContent", "allowedSenders"),
        ("links", "trustedDomains"),
        ("displayConversion", "protectedTerms"),
    ];

    /// <summary>
    /// 不論內容一律遮罩的欄位：AI 供應者的端點與它的來源（網址）、自訂動作的名稱與指示（使用者撰寫的提示詞）。
    /// </summary>
    private static readonly (string Section, string Property)[] MaskedFields =
    [
        ("ai", "baseAddress"),
        ("ai", "keyOrigin"),
        ("ai", "origin"),
        ("ai", "instructions"),
    ];

    /// <summary>鍵是應用程式的識別碼（命令識別碼像 <c>rules.manage</c>，形狀與網域相同）而不是個人資料的對照表。</summary>
    private static readonly (string Section, string Property)[] IdentifierKeyedMaps =
    [
        ("shortcuts", "customBindings"),
    ];

    /// <summary>
    /// AI 設定中供應者、模型設定檔與自訂動作的識別碼：以 32 個十六進位字元的隨機值保存，形狀與機密參照相同，但只是識別碼，照原樣保留
    /// （模型與供應者的對應因此仍然看得出來）。
    /// </summary>
    private static readonly (string Section, string Property)[] IdentifierFields =
    [
        ("ai", "id"),
        ("ai", "provider"),
        ("ai", "defaultModel"),
        ("ai", "bulkModel"),
        ("ai", "model"),
    ];

    /// <summary>自訂動作清單的欄位名稱：其中的 <c>name</c> 也是使用者撰寫的文字，一併遮罩。</summary>
    private const string CustomActionsProperty = "customActions";

    private static readonly string[] SecretNameSuffixes = ["key", "token", "secret", "password", "credential", "credentials"];

    /// <summary>
    /// 改寫整份設定檔（<c>{ "version": n, "sections": { ... } }</c>）的文字。無法解析時傳回 <see langword="null"/>：
    /// 無法判斷內容的檔案不放進匯出。
    /// </summary>
    public static JsonObject? MaskDocument(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }

        if (root is null)
        {
            return null;
        }

        var result = new JsonObject();
        foreach ((string name, JsonNode? value) in root.ToList())
        {
            root.Remove(name);
            if (name == SectionsProperty && value is JsonObject sections)
            {
                result[name] = MaskSections(sections);
            }
            else
            {
                result[name] = MaskValue(string.Empty, name, value, insideCustomAction: false);
            }
        }

        return result;
    }

    /// <summary>改寫所有區段（區段名稱到內容的物件）；傳回新的物件，不改變 <paramref name="sections"/>。</summary>
    public static JsonObject MaskSections(JsonObject sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        var result = new JsonObject();
        foreach ((string section, JsonNode? value) in sections)
        {
            result[section] = MaskValue(section, section, value?.DeepClone(), insideCustomAction: false);
        }

        return result;
    }

    private static JsonNode? MaskValue(string section, string property, JsonNode? node, bool insideCustomAction)
    {
        if (CountedLists.Contains((section, property)) && node is JsonArray counted)
        {
            return Count(counted.Count);
        }

        bool forceMask = MaskedFields.Contains((section, property))
            || (insideCustomAction && property == "name")
            || IsSecretName(property);

        return node switch
        {
            JsonObject obj => MaskObject(section, obj, insideCustomAction, checkKeys: !IdentifierKeyedMaps.Contains((section, property))),
            JsonArray array => MaskArray(section, property, array, insideCustomAction || (section == "ai" && property == CustomActionsProperty), forceMask),
            JsonValue value when value.GetValueKind() == JsonValueKind.String && IdentifierFields.Contains((section, property)) && SecretId.TryParse(value.GetValue<string>(), out _) => value,
            JsonValue value when value.GetValueKind() == JsonValueKind.String => MaskString(value.GetValue<string>(), forceMask),
            _ => node,
        };
    }

    private static JsonObject MaskObject(string section, JsonObject obj, bool insideCustomAction, bool checkKeys)
    {
        // 以位址或網域為鍵的對照表：鍵本身就是個人資料
        if (checkKeys && obj.Any(pair => IsSensitiveText(pair.Key)))
        {
            return Count(obj.Count);
        }

        var result = new JsonObject();
        foreach ((string name, JsonNode? value) in obj.ToList())
        {
            obj.Remove(name);
            result[name] = MaskValue(section, name, value, insideCustomAction);
        }

        return result;
    }

    private static JsonNode MaskArray(string section, string property, JsonArray array, bool insideCustomAction, bool forceMask)
    {
        var items = array.ToList();
        array.Clear();
        var result = new JsonArray();
        foreach (JsonNode? item in items)
        {
            JsonNode? masked = item is JsonValue value && value.GetValueKind() == JsonValueKind.String
                ? MaskString(value.GetValue<string>(), forceMask)
                : MaskValue(section, property, item, insideCustomAction);

            // 清單中有任何被遮罩的文字：留下數量就好，逐項的遮罩只是一串相同的符號
            if (masked is JsonValue text && text.GetValueKind() == JsonValueKind.String && text.GetValue<string>() == SensitiveDataRedactor.Mask)
            {
                return Count(items.Count);
            }

            result.Add(masked);
        }

        return result;
    }

    private static JsonValue MaskString(string text, bool forceMask) =>
        JsonValue.Create(forceMask || IsSensitiveText(text) ? SensitiveDataRedactor.Mask : SensitiveDataRedactor.Redact(text));

    private static JsonObject Count(int count) => new() { [CountProperty] = count };

    private static bool IsSecretName(string property) =>
        SecretNameSuffixes.Any(suffix => property.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

    private static bool IsSensitiveText(string text) =>
        SecretId.TryParse(text, out _)
        || text.Contains('@', StringComparison.Ordinal)
        || text.Contains("://", StringComparison.Ordinal)
        || DomainName().IsMatch(text);

    /// <summary>像主機名稱的文字：至少兩段，最後一段是字母（例如 <c>example.com</c>）；版本號（<c>1.2.3</c>）不符合。</summary>
    [GeneratedRegex(@"^(?:[A-Za-z0-9-]+\.)+[A-Za-z]{2,}\.?$", RegexOptions.CultureInvariant)]
    private static partial Regex DomainName();
}
