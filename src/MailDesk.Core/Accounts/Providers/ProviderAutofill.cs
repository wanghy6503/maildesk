using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace MailDesk.Core.Accounts.Providers;

/// <summary>
/// 新增帳號時的自動帶入：依位址找內建描述或猜測伺服器，以及手動設定時依連接埠帶入加密方式。
/// 全部是純函式：只查本機的描述表，不連線、不查 DNS，也不向任何第三方服務送出網域或位址。
/// </summary>
public static class ProviderAutofill
{
    private const int GuessedImapPort = 993;
    private const int GuessedSmtpPort = 465;

    /// <summary>依使用者輸入的位址產生建議值。</summary>
    /// <param name="address">
    /// 使用者輸入的位址。去掉頭尾空白後，最後一個 @ 之前與之後都必須有內容；網域不分大小寫，國際化網域轉成 ASCII 形式後比對。
    /// </param>
    /// <param name="suggestion">
    /// 網域精確等於某個內建描述的網域時（子網域不算），來源是 <see cref="SuggestionSource.MatchedProvider"/>，伺服器與驗證方式取自描述；
    /// 否則來源是 <see cref="SuggestionSource.GuessedFromDomain"/>，收信是 <c>imap.</c> 加網域的 993、寄信是 <c>smtp.</c> 加網域的 465，
    /// 都是連線即加密，以密碼驗證，使用者名稱是完整位址。
    /// </param>
    /// <returns>位址可以解讀時為 <see langword="true"/>；沒有 @、@ 前後是空的，或網域不是合法的主機名稱（含無法轉成 ASCII 的國際化網域）時為 <see langword="false"/>。</returns>
    public static bool TrySuggest(string? address, [NotNullWhen(true)] out ConnectionSuggestion? suggestion)
    {
        if (!TryParseAddress(address, out string localPart, out string asciiDomain))
        {
            suggestion = null;
            return false;
        }

        suggestion = MailProviders.FindByDomain(asciiDomain) is { } provider
            ? FromProvider(SuggestionSource.MatchedProvider, provider, localPart, asciiDomain)
            : Guess(localPart, asciiDomain);
        return true;
    }

    /// <summary>使用者選擇了供應者時，依該描述與位址產生建議值，不論位址的網域是否屬於該描述（例如自訂網域的 Google Workspace）。</summary>
    /// <param name="provider">使用者選擇的描述。</param>
    /// <param name="address">使用者輸入的位址；規則與 <see cref="TrySuggest"/> 相同。</param>
    /// <param name="suggestion">來源是 <see cref="SuggestionSource.ChosenProvider"/>，伺服器、驗證方式與使用者名稱的形式取自 <paramref name="provider"/>。</param>
    /// <returns>位址可以解讀時為 <see langword="true"/>。</returns>
    public static bool TrySuggestFor(MailProviderDescriptor provider, string? address, [NotNullWhen(true)] out ConnectionSuggestion? suggestion)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (!TryParseAddress(address, out string localPart, out string asciiDomain))
        {
            suggestion = null;
            return false;
        }

        suggestion = FromProvider(SuggestionSource.ChosenProvider, provider, localPart, asciiDomain);
        return true;
    }

    /// <summary>手動設定時，依連接埠建議加密方式：993、465 是連線即加密；143、587、25 是 STARTTLS。</summary>
    /// <param name="port">使用者輸入的連接埠。</param>
    /// <returns>建議的加密方式；其他連接埠（含不合法的值）沒有建議，為 <see langword="null"/>，由使用者選擇。永遠不會建議不加密。</returns>
    public static ConnectionSecurity? SuggestSecurity(int port) => port switch
    {
        993 or 465 => ConnectionSecurity.SslOnConnect,
        143 or 587 or 25 => ConnectionSecurity.StartTls,
        _ => null,
    };

    private static ConnectionSuggestion FromProvider(SuggestionSource source, MailProviderDescriptor provider, string localPart, string asciiDomain)
    {
        string address = localPart + "@" + asciiDomain;
        string userName = provider.UserNameForm == UserNameForm.LocalPart ? localPart : address;
        return new ConnectionSuggestion(
            source,
            provider,
            address,
            Server(provider.Incoming, userName, provider.Authentication),
            Server(provider.Outgoing, userName, provider.Authentication));
    }

    private static ConnectionSuggestion Guess(string localPart, string asciiDomain)
    {
        string address = localPart + "@" + asciiDomain;
        return new ConnectionSuggestion(
            SuggestionSource.GuessedFromDomain,
            Provider: null,
            address,
            new ServerSuggestion("imap." + asciiDomain, GuessedImapPort, ConnectionSecurity.SslOnConnect, address, AuthenticationMethod.Password),
            new ServerSuggestion("smtp." + asciiDomain, GuessedSmtpPort, ConnectionSecurity.SslOnConnect, address, AuthenticationMethod.Password));
    }

    private static ServerSuggestion Server(ServerEndpoint endpoint, string userName, AuthenticationMethod authentication) =>
        new(endpoint.Host, endpoint.Port, endpoint.Security, userName, authentication);

    private static bool TryParseAddress(string? address, out string localPart, out string asciiDomain)
    {
        localPart = string.Empty;
        asciiDomain = string.Empty;
        if (address is null)
        {
            return false;
        }

        string trimmed = address.Trim();

        // 引號括住的本地部分可以含有 @，網域不行，所以以最後一個 @ 分開
        int at = trimmed.LastIndexOf('@');
        if (at <= 0 || at == trimmed.Length - 1)
        {
            return false;
        }

        string domain = trimmed[(at + 1)..];

        // 結尾的點代表根網域，組成的主機名稱與比對都會出錯，視為不合法
        if (domain.EndsWith('.'))
        {
            return false;
        }

        try
        {
            // 嚴格的主機名稱規則：拒絕空白、底線等不能出現在主機名稱中的字元，以及空的標籤
            var idn = new IdnMapping { UseStd3AsciiRules = true };
            asciiDomain = idn.GetAscii(domain).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return false;
        }

        localPart = trimmed[..at];
        return true;
    }
}
