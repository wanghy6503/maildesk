using System.Text.Json;
using System.Text.Json.Serialization;

namespace MailDesk.Infrastructure.Calendar.Storage;

/// <summary>
/// 帳號的行事曆同步設定，存在帳號的 <c>calendar_sync</c> 欄位（帶版本的 JSON）。空物件表示從未開啟。
/// </summary>
/// <param name="Enabled">是否開啟。</param>
/// <param name="ServiceUrl">探索成功的起點；之後每一輪從它重新列出行事曆。沒有開啟時為 <see langword="null"/>。</param>
/// <param name="UserUrl">使用者輸入的網址；沒有時為 <see langword="null"/>。</param>
public sealed record CalendarAccountSettings(bool Enabled, Uri? ServiceUrl, Uri? UserUrl)
{
    /// <summary>目前寫入的版本。</summary>
    public const int CurrentVersion = 1;

    /// <summary>沒有開啟。</summary>
    public static CalendarAccountSettings Disabled { get; } = new(false, null, null);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Serialize() => JsonSerializer.Serialize(new Document(CurrentVersion, Enabled, ServiceUrl?.AbsoluteUri, UserUrl?.AbsoluteUri), Options);

    /// <summary>
    /// 讀出設定。內容無法解讀、由較新的版本寫入或網址不是 https 時當作沒有開啟：
    /// 行事曆是伺服器的快取，重新開啟就能復原，不應該因為這一欄而讓帳號無法使用。
    /// </summary>
    public static CalendarAccountSettings Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Disabled;
        }

        Document? document;
        try
        {
            document = JsonSerializer.Deserialize<Document>(json, Options);
        }
        catch (JsonException)
        {
            return Disabled;
        }

        if (document is null || document.Version is < 1 or > CurrentVersion || !document.Enabled)
        {
            return Disabled;
        }

        Uri? service = Https(document.ServiceUrl);
        return service is null ? Disabled : new CalendarAccountSettings(true, service, Https(document.UserUrl));
    }

    private static Uri? Https(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;

    private sealed record Document(int Version, bool Enabled, string? ServiceUrl, string? UserUrl);
}
