using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Accounts.Settings;

/// <summary>
/// 以精靈重新設定一個既有的帳號：帳號、它的位址與顯示名稱，以及目前的連線設定（無法使用時為 <see langword="null"/>）。
/// 精靈以 <see cref="Suggestion"/> 帶入設定步驟，完成時以 <see cref="PasswordAccountRequest.ReplacesAccount"/>
/// 或 <see cref="OAuthAccountRequest.ReplacesAccount"/> 取代這個帳號的設定。
/// </summary>
/// <param name="Account">要重新設定的帳號。</param>
/// <param name="Address">帳號的位址；重新設定不能改變它。</param>
/// <param name="DisplayName">帳號的顯示名稱（重新設定不改變它，只用於精靈的欄位）。</param>
/// <param name="Current">目前的連線設定；無法使用時為 <see langword="null"/>，改以位址的自動帶入猜測。</param>
public sealed record AccountReconfiguration(AccountId Account, string Address, string DisplayName, AccountConnectionSettings? Current)
{
    /// <summary>
    /// 帶入精靈的建議值：
    /// OAuth 帳號（設定中有 OAuth 用戶端，或自動帶入判斷是 OAuth 供應者）是該供應者，精靈前往登入步驟；
    /// 其他一律不指定供應者，精靈前往手動設定步驟，伺服器取自目前的設定，設定無法使用時取自自動帶入的建議（含內建的密碼類供應者的伺服器）。
    /// </summary>
    public ConnectionSuggestion Suggestion()
    {
        bool guessed = ProviderAutofill.TrySuggest(Address, out ConnectionSuggestion? autofill);
        if (Current is { } current)
        {
            if (current.OAuthClient is { } client)
            {
                MailProviderDescriptor provider = client.Provider == OAuthProvider.Google ? MailProviders.Google : MailProviders.Microsoft;
                if (ProviderAutofill.TrySuggestFor(provider, Address, out ConnectionSuggestion? oauth))
                {
                    return oauth;
                }
            }

            return new ConnectionSuggestion(
                SuggestionSource.ChosenProvider,
                null,
                autofill?.Address ?? Address,
                FromSettings(current.Incoming),
                FromSettings(current.Outgoing));
        }

        if (guessed && autofill!.OAuthProvider is not null)
        {
            return autofill;
        }

        return guessed
            ? autofill! with { Provider = null }
            : new ConnectionSuggestion(
                SuggestionSource.GuessedFromDomain,
                null,
                Address,
                new ServerSuggestion(string.Empty, 993, ConnectionSecurity.SslOnConnect, Address, AuthenticationMethod.Password),
                new ServerSuggestion(string.Empty, 465, ConnectionSecurity.SslOnConnect, Address, AuthenticationMethod.Password));
    }

    // 驗證方式一律是密碼：OAuth 帳號在上面以供應者的描述帶入
    private static ServerSuggestion FromSettings(ServerSettings server) =>
        new(server.Host, server.Port, server.Security, server.UserName, AuthenticationMethod.Password);
}
