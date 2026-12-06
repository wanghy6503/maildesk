using System.Text.Json;
using System.Text.Json.Serialization;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.SavedSearches;

/// <summary>
/// 搜尋範圍（檢視描述去掉搜尋文字）與 JSON 的轉換。同一個範圍一律寫成同一個字串，資料表才能以它判斷是否為同一筆。
/// </summary>
/// <remarks>
/// 列舉以名稱保存（駝峰式），所以列舉值的順序改變不影響已保存的資料。讀到無法解析的內容、不認得的種類或篩選，
/// 或不合法的組合（例如資料夾的種類沒有資料夾）時，範圍視為所有帳號的所有郵件：紀錄仍然可以開啟，只是範圍變大。
/// </remarks>
public static class SearchScopeJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    /// <summary>範圍的 JSON；<see cref="MailboxView.SearchText"/> 不寫入。</summary>
    public static string Write(MailboxView scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var data = new ScopeData(scope.Kind, scope.Account?.Value, scope.Folder?.Value, scope.Filter, scope.SearchIncludesTrashAndSpam);
        return JsonSerializer.Serialize(data, Options);
    }

    /// <summary>由 JSON 還原範圍（不是搜尋結果的檢視描述）。</summary>
    public static MailboxView Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            if (JsonSerializer.Deserialize<ScopeData>(json, Options) is not { } data)
            {
                return Fallback;
            }

            AccountId? account = data.Account is { } a ? new AccountId(a) : null;
            FolderId? folder = data.Folder is { } f ? new FolderId(f) : null;
            return new MailboxView(data.Kind, account, folder)
            {
                Filter = data.Filter,
                SearchIncludesTrashAndSpam = data.TrashAndSpam,
            };
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or NotSupportedException)
        {
            return Fallback;
        }
    }

    private static MailboxView Fallback => new(MailboxViewKind.AllMail);

    private sealed record ScopeData(MailboxViewKind Kind, long? Account, long? Folder, ThreadFilter Filter, bool TrashAndSpam);
}
