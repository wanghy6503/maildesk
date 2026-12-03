using System.Globalization;

namespace MailDesk.Core.Accounts.Providers;

/// <summary>建議值的來源；介面以不同方式呈現。</summary>
public enum SuggestionSource
{
    /// <summary>位址的網域屬於某個內建描述。</summary>
    MatchedProvider,

    /// <summary>使用者選擇了供應者（例如託管在 Google 或 Microsoft 的自訂網域）。</summary>
    ChosenProvider,

    /// <summary>沒有符合的描述，依網域猜測 <c>imap.</c> 與 <c>smtp.</c> 開頭的主機；使用者必須確認。</summary>
    GuessedFromDomain,
}

/// <summary>
/// 一個伺服器的建議值：除了機密參照與放行憑證之外，<see cref="ServerSettings"/> 需要的所有欄位。
/// 使用者的修改以 <c>with</c> 運算式套用，再以 <see cref="ToServerSettings"/> 組成設定。
/// </summary>
/// <remarks>
/// 建議值本身不驗證：使用者修改到一半的值（例如空白的主機）也可以存在，驗證只發生在 <see cref="ToServerSettings"/>，
/// 規則與 <see cref="ServerSettings"/> 完全相同。<see cref="ToString"/> 不輸出使用者名稱：它通常就是電子郵件位址。
/// </remarks>
/// <param name="Host">主機名稱。</param>
/// <param name="Port">連接埠。</param>
/// <param name="Security">加密方式。建議值永遠是加密的；不加密只能由使用者明確改成。</param>
/// <param name="UserName">登入的使用者名稱。</param>
/// <param name="Authentication">驗證方式。</param>
public sealed record ServerSuggestion(string Host, int Port, ConnectionSecurity Security, string UserName, AuthenticationMethod Authentication)
{
    /// <summary>在機密建立之後，把建議值（含使用者的修改）組成伺服器設定。</summary>
    /// <param name="secret">密碼或 refresh token 的參照。</param>
    /// <param name="pinnedCertificate">使用者在登入檢查中放行的憑證指紋；沒有時為 <see langword="null"/>。</param>
    /// <exception cref="ArgumentException">任何一個值不合法；規則與 <see cref="ServerSettings"/> 的建構式相同。</exception>
    public ServerSettings ToServerSettings(SecretId secret, string? pinnedCertificate = null) =>
        new(Host, Port, Security, UserName, Authentication, secret, pinnedCertificate);

    public override string ToString() =>
        $"{Host}:{Port.ToString(CultureInfo.InvariantCulture)} {Security} {Authentication}";
}

/// <summary>新增帳號時，依位址（與選擇的供應者）得到的收信與寄信伺服器建議值。由 <see cref="ProviderAutofill"/> 產生。</summary>
/// <remarks>
/// 建議值必須通過登入檢查才會被保存。<see cref="ToString"/> 不輸出位址與使用者名稱。
/// </remarks>
/// <param name="Source">建議值的來源。</param>
/// <param name="Provider">符合或選擇的描述；依網域猜測時為 <see langword="null"/>。</param>
/// <param name="Address">正規化後的位址：去掉頭尾空白，網域轉成小寫 ASCII（國際化網域以 ASCII 形式）。</param>
/// <param name="Incoming">收信（IMAP）伺服器的建議值。</param>
/// <param name="Outgoing">寄信（SMTP）伺服器的建議值。</param>
public sealed record ConnectionSuggestion(
    SuggestionSource Source,
    MailProviderDescriptor? Provider,
    string Address,
    ServerSuggestion Incoming,
    ServerSuggestion Outgoing)
{
    /// <summary>以 OAuth 驗證時登入的 OAuth 供應者；以密碼驗證時為 <see langword="null"/>。</summary>
    public OAuthProvider? OAuthProvider => Provider?.OAuthProvider;

    public override string ToString() =>
        $"{Source} {Provider?.Id ?? "no provider"} incoming {Incoming} outgoing {Outgoing}";
}
