using System.Text.Json;
using System.Text.Json.Serialization;

namespace MailDesk.Infrastructure.Calendar.Storage;

/// <summary>
/// 帳號的行事曆同步設定，存在帳號的 <c>calendar_sync</c> 欄位（帶版本的 JSON）。空物件表示從未開啟。
/// </summary>
/// <param name="Enabled">是否開啟。</param>
/// <param name="ServiceUrl">探索成功的起點；之後每一輪從它重新列出行事曆。沒有開啟時為 <see langword="null"/>。</param>
/// <param name="UserUrl">使用者輸入的網址；沒有時為 <see langword="null"/>。</param>
/// <remarks>
/// 已授予的 OAuth 範圍（<see cref="GrantedScopes"/>）在關閉同步後仍保留：關閉同步不撤銷授權，再次開啟時不必重新同意。
/// </remarks>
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

    /// <summary>已授予的 OAuth 範圍（Google 帳號的行事曆範圍），依授予的順序；較早版本寫入的設定沒有這一欄，視為沒有。</summary>
    public IReadOnlyList<string> GrantedScopes { get; init; } = [];

    public string Serialize() => JsonSerializer.Serialize(
        new Document(CurrentVersion, Enabled, ServiceUrl?.AbsoluteUri, UserUrl?.AbsoluteUri) { GrantedScopes = GrantedScopes.Count == 0 ? null : [.. GrantedScopes] },
        Options);

    public bool Equals(CalendarAccountSettings? other) =>
        other is not null
        && Enabled == other.Enabled
        && ServiceUrl == other.ServiceUrl
        && UserUrl == other.UserUrl
        && GrantedScopes.SequenceEqual(other.GrantedScopes, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Enabled, ServiceUrl, UserUrl, GrantedScopes.Count);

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

        if (document is null || document.Version is < 1 or > CurrentVersion)
        {
            return Disabled;
        }

        string[] granted = [.. (document.GrantedScopes ?? []).Where(scope => !string.IsNullOrWhiteSpace(scope)).Distinct(StringComparer.Ordinal)];
        Uri? service = Https(document.ServiceUrl);
        return document.Enabled && service is not null
            ? new CalendarAccountSettings(true, service, Https(document.UserUrl)) { GrantedScopes = granted }
            : Disabled with { GrantedScopes = granted };
    }

    private static Uri? Https(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;

    private sealed record Document(int Version, bool Enabled, string? ServiceUrl, string? UserUrl)
    {
        public string[]? GrantedScopes { get; init; }
    }
}
