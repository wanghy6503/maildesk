using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.OAuth;

namespace MailDesk.Infrastructure.Accounts;

/// <summary>
/// 連線時取得憑證：密碼由機密儲存讀取；OAuth 由 <see cref="OAuthTokenManager"/> 取得 access token，
/// 收信與寄信參照同一個 refresh token，所以共用同一份快取。使用者名稱一律取自伺服器設定。
/// </summary>
public sealed class MailCredentialSource : IMailCredentialSource
{
    private readonly ISecretStore _secrets;
    private readonly OAuthTokenManager _tokens;

    public MailCredentialSource(ISecretStore secrets, OAuthTokenManager tokens)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(tokens);
        _secrets = secrets;
        _tokens = tokens;
    }

    public async ValueTask<MailCredential> GetAsync(AccountConnectionSettings settings, MailService service, CancellationToken cancellationToken = default)
    {
        ServerSettings server = Server(settings, service);
        if (server.Authentication == AuthenticationMethod.Password)
        {
            return _secrets.Read(server.Secret) switch
            {
                SecretFound found => new PasswordCredential(server.UserName, found.Value),
                SecretMissing => throw new MailErrorException(new MailError(MailErrorReason.SecretMissing, "password")),
                _ => throw new MailErrorException(new MailError(MailErrorReason.SecretUndecryptable, "password")),
            };
        }

        // 連線設定的建構式保證以 OAuth 驗證的設定一定有用戶端
        OAuthAccessToken token = await _tokens.GetAccessTokenAsync(settings.OAuthClient!, server.Secret, cancellationToken).ConfigureAwait(false);
        return new AccessTokenCredential(server.UserName, token.Value, token.ExpiresAt);
    }

    public void Reject(AccountConnectionSettings settings, MailService service, MailCredential rejected)
    {
        ArgumentNullException.ThrowIfNull(rejected);
        ServerSettings server = Server(settings, service);
        if (server.Authentication == AuthenticationMethod.OAuth2 && rejected is AccessTokenCredential accessToken)
        {
            _tokens.Reject(server.Secret, accessToken.AccessToken);
        }
    }

    private static ServerSettings Server(AccountConnectionSettings settings, MailService service)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return service switch
        {
            MailService.Incoming => settings.Incoming,
            MailService.Outgoing => settings.Outgoing,
            _ => throw new ArgumentOutOfRangeException(nameof(service), "The mail service is not a defined value."),
        };
    }
}
