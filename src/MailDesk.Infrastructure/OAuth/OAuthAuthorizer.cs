using System.Net.Sockets;
using System.Text;
using MailDesk.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>
/// OAuth 授權碼流程（PKCE S256、state、本機轉址）的實作，以及撤銷。不使用任何 OAuth 函式庫：
/// 需要的協定只有授權網址、一次權杖交換、刷新與撤銷，自行實作才能讓 refresh token 是本專案機密儲存中的一個機密，
/// 並完全掌握日誌遮罩與錯誤分類。
/// </summary>
/// <remarks>
/// 授權碼、code verifier、access token、refresh token 與用戶端密鑰都不寫入日誌、例外訊息或 <see cref="object.ToString"/>；
/// 日誌只記錄供應者、轉址的埠、結果、錯誤的原因與診斷代碼，以及機密參照的前幾碼。
/// </remarks>
public sealed partial class OAuthAuthorizer : IOAuthAuthorizer
{
    /// <summary>等待瀏覽器轉址的時間上限。</summary>
    internal static readonly TimeSpan AuthorizationTimeout = TimeSpan.FromMinutes(10);

    private readonly OAuthTokenManager _tokens;
    private readonly ISecretStore _secrets;
    private readonly ISystemBrowser _browser;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public OAuthAuthorizer(OAuthTokenManager tokens, ISecretStore secrets, ISystemBrowser browser, TimeProvider timeProvider, ILogger<OAuthAuthorizer> logger)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _tokens = tokens;
        _secrets = secrets;
        _browser = browser;
        _time = timeProvider;
        _logger = logger;
    }

    public async Task<OAuthSignInResult> SignInAsync(
        OAuthClientRegistration client,
        string? expectedAddress = null,
        Action<OAuthAuthorizationStarted>? authorizationStarted = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        OAuthProviderDescriptor descriptor = OAuthProviderDescriptor.For(client.Provider);
        if (cancellationToken.IsCancellationRequested)
        {
            return Finish(client.Provider, OAuthSignInResult.Cancelled());
        }

        // 先確認用戶端密鑰讀得到，才不會讓使用者在瀏覽器登入完才發現無法交換
        string? clientSecret = null;
        if (descriptor.RequiresClientSecret)
        {
            if (client.ClientSecret is not { } secretId)
            {
                return Finish(client.Provider, OAuthSignInResult.Failed(new MailError(MailErrorReason.ClientRegistrationInvalid, "client-secret-absent")));
            }

            try
            {
                clientSecret = _tokens.ReadSecret(secretId, "client-secret");
            }
            catch (MailErrorException exception)
            {
                return Finish(client.Provider, OAuthSignInResult.Failed(exception.Error));
            }
        }

        string codeVerifier = OAuthProtocol.NewCodeVerifier();
        string state = OAuthProtocol.NewState();
        LoopbackRedirectReceiver receiver;
        try
        {
            receiver = LoopbackRedirectReceiver.Start(descriptor, state, _time, _logger);
        }
        catch (SocketException exception)
        {
            ListenerUnavailable(_logger, exception.SocketErrorCode);
            return Finish(client.Provider, OAuthSignInResult.Failed(new MailError(MailErrorReason.Unreachable, "loopback-listener")));
        }

        string redirectUri = receiver.RedirectUri;
        LoopbackRedirect redirect;
        int rejected;
        await using (receiver.ConfigureAwait(false))
        {
            Uri authorizationUri = AuthorizationUri(descriptor, client, redirectUri, state, OAuthProtocol.CodeChallenge(codeVerifier));
            using var timeout = new CancellationTokenSource(AuthorizationTimeout, _time);
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            bool opened = _browser.TryOpen(authorizationUri);
            SignInStarted(_logger, client.Provider, receiver.Port, receiver.ListensOnIPv6, opened);
            authorizationStarted?.Invoke(new OAuthAuthorizationStarted(authorizationUri, opened));
            try
            {
                redirect = await receiver.ReceiveAsync(waiting.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Finish(client.Provider, OAuthSignInResult.Cancelled(receiver.RejectedRedirects));
            }
            catch (OperationCanceledException)
            {
                return Finish(client.Provider, OAuthSignInResult.TimedOut(receiver.RejectedRedirects));
            }

            rejected = receiver.RejectedRedirects;
        }

        if (redirect.Error is { } error)
        {
            MailErrorReason reason = OAuthErrorClassifier.ClassifyAuthorizationError(error);
            return Finish(client.Provider, OAuthSignInResult.Failed(new MailError(reason, $"authorize; error={OAuthErrorClassifier.SafeCode(error)}"), rejected));
        }

        var form = new List<KeyValuePair<string, string>>
        {
            new("grant_type", "authorization_code"),
            new("code", redirect.Code!),
            new("redirect_uri", redirectUri),
            new("client_id", client.ClientId),
            new("code_verifier", codeVerifier),
        };
        if (clientSecret is not null)
        {
            form.Add(new("client_secret", clientSecret));
        }

        if (descriptor.SendsScopeInTokenRequests)
        {
            form.Add(new("scope", descriptor.ScopeParameter));
        }

        DateTimeOffset requestedAt = _time.GetUtcNow();
        OAuthTokenResponse response;
        try
        {
            response = await _tokens.Endpoint.RequestTokenAsync(descriptor.TokenEndpointFor(client), form, cancellationToken).ConfigureAwait(false);
        }
        catch (MailErrorException exception)
        {
            return Finish(client.Provider, OAuthSignInResult.Failed(exception.Error, rejected));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Finish(client.Provider, OAuthSignInResult.Cancelled(rejected));
        }

        // 沒有 refresh token 就無法在之後連線；Microsoft 在沒有授予 offline_access 時不發給它
        if (response.RefreshToken is not { } refreshToken)
        {
            return Finish(client.Provider, OAuthSignInResult.Failed(new MailError(MailErrorReason.ScopeNotGranted, "no-refresh-token"), rejected));
        }

        if (!OAuthProtocol.GrantsAll(response.Scope, descriptor.MailScopes))
        {
            return Finish(client.Provider, OAuthSignInResult.Failed(new MailError(MailErrorReason.ScopeNotGranted, "mail-scope"), rejected));
        }

        if (OAuthProtocol.ReadAddress(response.IdToken, descriptor.AddressClaims) is not { } address)
        {
            return Finish(client.Provider, OAuthSignInResult.Failed(new MailError(MailErrorReason.UnexpectedResponse, "id_token-address"), rejected));
        }

        if (expectedAddress is not null && !string.Equals(address, expectedAddress.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return Finish(client.Provider, OAuthSignInResult.WrongAccount(address, rejected));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Finish(client.Provider, OAuthSignInResult.Cancelled(rejected));
        }

        SecretId created = _secrets.Create(refreshToken);
        _tokens.Store(created, new OAuthAccessToken(response.AccessToken, requestedAt + (response.ExpiresIn ?? OAuthTokenManager.DefaultLifetime)));
        SignInSucceeded(_logger, client.Provider, created.LogPrefix);
        return Finish(client.Provider, OAuthSignInResult.Success(created, address, rejected));
    }

    public async Task<OAuthRevocationResult> RevokeAsync(OAuthClientRegistration client, SecretId refreshToken, CancellationToken cancellationToken = default) =>
        await _tokens.RevokeAsync(client, refreshToken, cancellationToken).ConfigureAwait(false);

    public void ForgetAccessToken(SecretId refreshToken) => _tokens.Forget(refreshToken);

    /// <summary>授權網址：描述中的 https 授權端點，加上流程的參數與描述的額外參數。</summary>
    private static Uri AuthorizationUri(OAuthProviderDescriptor descriptor, OAuthClientRegistration client, string redirectUri, string state, string codeChallenge)
    {
        var parameters = new List<KeyValuePair<string, string>>
        {
            new("client_id", client.ClientId),
            new("redirect_uri", redirectUri),
            new("response_type", "code"),
            new("scope", descriptor.ScopeParameter),
            new("state", state),
            new("code_challenge", codeChallenge),
            new("code_challenge_method", "S256"),
        };
        parameters.AddRange(descriptor.AuthorizationParameters);
        var builder = new StringBuilder(descriptor.AuthorizationEndpointFor(client).AbsoluteUri);
        char separator = '?';
        foreach ((string name, string value) in parameters)
        {
            builder.Append(separator).Append(Uri.EscapeDataString(name)).Append('=').Append(Uri.EscapeDataString(value));
            separator = '&';
        }

        return new Uri(builder.ToString(), UriKind.Absolute);
    }

    private OAuthSignInResult Finish(OAuthProvider provider, OAuthSignInResult result)
    {
        SignInFinished(_logger, provider, result.Outcome, result.Error?.Reason, result.Error?.Diagnostic ?? "-", result.RejectedRedirects);
        return result;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "OAuth sign-in with {Provider} waits for the redirect on port {Port} (IPv6 {IPv6}); browser opened {BrowserOpened}")]
    private static partial void SignInStarted(ILogger logger, OAuthProvider provider, int port, bool iPv6, bool browserOpened);

    [LoggerMessage(Level = LogLevel.Information, Message = "OAuth sign-in with {Provider} saved refresh token {SecretPrefix}")]
    private static partial void SignInSucceeded(ILogger logger, OAuthProvider provider, string secretPrefix);

    [LoggerMessage(Level = LogLevel.Information, Message = "OAuth sign-in with {Provider} finished: {Outcome} {Reason} ({Diagnostic}); {RejectedRedirects} redirect requests rejected")]
    private static partial void SignInFinished(ILogger logger, OAuthProvider provider, OAuthSignInOutcome outcome, MailErrorReason? reason, string diagnostic, int rejectedRedirects);

    [LoggerMessage(Level = LogLevel.Warning, Message = "OAuth redirect receiver could not listen on the loopback address ({SocketError})")]
    private static partial void ListenerUnavailable(ILogger logger, SocketError socketError);
}
