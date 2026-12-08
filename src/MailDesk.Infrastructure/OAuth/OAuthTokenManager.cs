using System.Globalization;
using System.Text.Json.Serialization;
using MailDesk.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>記憶體中的 access token 與它的到期時間。<see cref="ToString"/> 不輸出權杖。</summary>
public sealed class OAuthAccessToken
{
    public OAuthAccessToken(string value, DateTimeOffset expiresAt)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        Value = value;
        ExpiresAt = expiresAt;
    }

    /// <summary>權杖本身。只交給連線的驗證，不寫入日誌、例外訊息或任何檔案。</summary>
    [JsonIgnore]
    public string Value { get; }

    public DateTimeOffset ExpiresAt { get; }

    public override string ToString() => $"access token expiring at {ExpiresAt.ToString("O", CultureInfo.InvariantCulture)}";
}

/// <summary>
/// access token 的快取與刷新。access token 只在記憶體中，以 refresh token 的機密參照與授權範圍的種類為鍵：
/// 同一個帳號的收信與寄信參照同一個 refresh token，所以共用一份郵件的權杖；通訊錄與行事曆的權杖分別快取（不同的資源）。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>剩餘有效時間少於 5 分鐘時先刷新；回應沒有 <c>expires_in</c> 時視為 1 小時。</item>
/// <item>
/// 同一個 refresh token 同時只有一個刷新請求：同一種範圍的呼叫等待進行中的刷新的結果（包含失敗），不同種類的刷新依序進行，
/// 所以輪替得到的 refresh token 不會被另一個同時的刷新覆蓋。刷新不因某個呼叫端取消而中止。
/// </item>
/// <item>郵件以外的範圍：回應列出的授予範圍缺少那個種類的範圍，或伺服器表示沒有同意時，以「未授予範圍」失敗。</item>
/// <item>
/// 回應帶有新的 refresh token（輪替）時，先以 <see cref="ISecretStore.Replace"/> 寫入，再使用新的 access token。
/// 寫入失敗時記錄錯誤，本次執行仍使用新的 access token，之後的刷新也使用記憶體中新的 refresh token，並再試一次寫入；
/// 舊的 refresh token 在輪替後可能已經失效，不能再用。
/// </item>
/// </list>
/// </remarks>
public sealed partial class OAuthTokenManager
{
    /// <summary>剩餘有效時間少於這個值時先刷新，讓連線與一般的命令不會在途中遇到權杖到期。</summary>
    internal static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(5);

    /// <summary>回應沒有 <c>expires_in</c> 時的有效期間。</summary>
    internal static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(1);

    private readonly Lock _gate = new();
    private readonly Dictionary<SecretId, Entry> _entries = [];
    private readonly ISecretStore _secrets;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    /// <param name="httpClient">送出權杖與撤銷請求；不應自動跟隨轉址。每個請求另有 30 秒的期限。</param>
    /// <param name="secrets">refresh token 與用戶端密鑰的機密。</param>
    /// <param name="timeProvider">判斷到期與請求逾時的時間來源。</param>
    /// <param name="logger">日誌；只記錄機密參照的前幾碼、錯誤的原因與診斷代碼。</param>
    public OAuthTokenManager(HttpClient httpClient, ISecretStore secrets, TimeProvider timeProvider, ILogger<OAuthTokenManager> logger)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _secrets = secrets;
        _time = timeProvider;
        _logger = logger;
        Endpoint = new OAuthTokenEndpoint(httpClient, timeProvider);
    }

    internal OAuthTokenEndpoint Endpoint { get; }

    /// <summary>
    /// 取得 <paramref name="refreshToken"/> 的 access token：快取中有、而且剩餘至少 5 分鐘時直接回傳，否則先刷新。
    /// </summary>
    /// <param name="client">refresh token 所屬的用戶端（帳號連線設定中的那一份）。</param>
    /// <param name="refreshToken">refresh token 的機密參照，也是快取的鍵。</param>
    /// <param name="cancellationToken">只停止這個呼叫的等待；進行中的刷新照常完成，結果留給其他呼叫端。</param>
    /// <exception cref="MailErrorException">
    /// 刷新失敗：refresh token 或用戶端密鑰的機密不存在（<see cref="MailErrorReason.SecretMissing"/>）或無法解密
    /// （<see cref="MailErrorReason.SecretUndecryptable"/>）、授權失效、用戶端無效、政策、伺服器暫時無法服務、無法連線、逾時、回應無法解讀。
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public ValueTask<OAuthAccessToken> GetAccessTokenAsync(OAuthClientRegistration client, SecretId refreshToken, CancellationToken cancellationToken = default) =>
        GetAccessTokenAsync(client, refreshToken, OAuthScopeKind.Mail, cancellationToken);

    /// <summary>
    /// 取得 <paramref name="refreshToken"/> 對 <paramref name="kind"/> 的 access token；規則同郵件的權杖，各種類分別快取。
    /// </summary>
    /// <exception cref="MailErrorException">
    /// 刷新失敗（同郵件），以及郵件以外的範圍沒有授予（<see cref="MailErrorReason.ScopeNotGranted"/>）。
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public async ValueTask<OAuthAccessToken> GetAccessTokenAsync(OAuthClientRegistration client, SecretId refreshToken, OAuthScopeKind kind, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!OAuthProviderDescriptor.For(client.Provider).Supports(kind))
        {
            throw new MailErrorException(new MailError(MailErrorReason.ScopeNotGranted, $"unsupported-scope; kind={kind}"));
        }

        Task<OAuthAccessToken> refresh;
        lock (_gate)
        {
            Entry entry = EntryFor(refreshToken);
            Slot slot = entry.SlotFor(kind);
            if (slot.Token is { } cached && cached.ExpiresAt - _time.GetUtcNow() >= RefreshMargin)
            {
                return cached;
            }

            if (slot.Refresh is null)
            {
                // 刷新在執行緒集區上開始，絕不在持有鎖的時候同步執行；先等同一個 refresh token 的前一個刷新結束（不論成敗）
                Task previous = entry.Tail;
                slot.Refresh = Task.Run(async () =>
                {
                    await Task.WhenAny(previous).ConfigureAwait(false);
                    return await RefreshAsync(entry, slot, client, refreshToken, kind).ConfigureAwait(false);
                });
                entry.Tail = slot.Refresh;
            }

            refresh = slot.Refresh;
        }

        return await refresh.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 伺服器拒絕了 <paramref name="accessToken"/>：只有快取中仍是這個權杖時才丟棄它，下一次取得時重新刷新；
    /// 其他連線剛刷新的權杖不受影響。
    /// </summary>
    public void Reject(SecretId refreshToken, string accessToken)
    {
        ArgumentNullException.ThrowIfNull(accessToken);
        bool discarded = false;
        lock (_gate)
        {
            if (_entries.TryGetValue(refreshToken, out Entry? entry))
            {
                foreach (Slot slot in entry.Slots.Values)
                {
                    if (slot.Token is { } cached && string.Equals(cached.Value, accessToken, StringComparison.Ordinal))
                    {
                        slot.Token = null;
                        discarded = true;
                    }
                }
            }
        }

        if (discarded)
        {
            AccessTokenRejected(_logger, refreshToken.LogPrefix);
        }
    }

    /// <summary>
    /// 丟掉 <paramref name="refreshToken"/> 的快取（包含記憶體中尚未寫入的新 refresh token）。
    /// 進行中的刷新照常完成，但結果不再放進快取，輪替得到的 refresh token 也不再寫入這個機密。
    /// </summary>
    public void Forget(SecretId refreshToken)
    {
        lock (_gate)
        {
            _entries.Remove(refreshToken);
        }
    }

    /// <summary>登入時把交換得到的 access token 放進快取，之後的登入檢查不必立刻刷新。</summary>
    internal void Store(SecretId refreshToken, OAuthAccessToken token) => Store(refreshToken, OAuthScopeKind.Mail, token);

    /// <summary>把交換或確認同意時取得的 <paramref name="kind"/> 的 access token 放進快取。</summary>
    internal void Store(SecretId refreshToken, OAuthScopeKind kind, OAuthAccessToken token)
    {
        lock (_gate)
        {
            EntryFor(refreshToken).SlotFor(kind).Token = token;
        }
    }

    /// <summary>以撤銷端點撤銷 refresh token，然後丟掉它的快取。失敗只記錄並回報。</summary>
    internal async Task<OAuthRevocationResult> RevokeAsync(OAuthClientRegistration client, SecretId refreshToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        OAuthProviderDescriptor descriptor = OAuthProviderDescriptor.For(client.Provider);
        try
        {
            if (descriptor.RevocationEndpointFor(client) is not { } endpoint)
            {
                RevocationNotSupported(_logger, client.Provider, refreshToken.LogPrefix);
                return OAuthRevocationResult.NotSupported;
            }

            string? value;
            lock (_gate)
            {
                value = _entries.TryGetValue(refreshToken, out Entry? entry) ? entry.UnpersistedRefreshToken : null;
            }

            value ??= ReadSecret(refreshToken, "refresh-token");
            await Endpoint.RevokeAsync(endpoint, value, cancellationToken).ConfigureAwait(false);
            Revoked(_logger, client.Provider, refreshToken.LogPrefix);
            return OAuthRevocationResult.Revoked;
        }
        catch (MailErrorException exception)
        {
            RevocationFailed(_logger, client.Provider, refreshToken.LogPrefix, exception.Error.Reason, exception.Error.Diagnostic ?? "-");
            return OAuthRevocationResult.Failed(exception.Error);
        }
        finally
        {
            Forget(refreshToken);
        }
    }

    /// <summary>讀取機密；不存在或無法解密時以對應的原因失敗，診斷說明是哪一個機密。</summary>
    internal string ReadSecret(SecretId id, string which) => _secrets.Read(id) switch
    {
        SecretFound found => found.Value,
        SecretMissing => throw new MailErrorException(new MailError(MailErrorReason.SecretMissing, which)),
        _ => throw new MailErrorException(new MailError(MailErrorReason.SecretUndecryptable, which)),
    };

    private Entry EntryFor(SecretId refreshToken)
    {
        if (!_entries.TryGetValue(refreshToken, out Entry? entry))
        {
            entry = new Entry();
            _entries.Add(refreshToken, entry);
        }

        return entry;
    }

    private async Task<OAuthAccessToken> RefreshAsync(Entry entry, Slot slot, OAuthClientRegistration client, SecretId refreshToken, OAuthScopeKind kind)
    {
        OAuthAccessToken? token = null;
        try
        {
            token = await RefreshCoreAsync(entry, client, refreshToken, kind).ConfigureAwait(false);
            AccessTokenRefreshed(_logger, client.Provider, kind, refreshToken.LogPrefix, token.ExpiresAt);
            return token;
        }
        catch (MailErrorException exception)
        {
            RefreshFailed(_logger, client.Provider, kind, refreshToken.LogPrefix, exception.Error.Reason, exception.Error.Diagnostic ?? "-");
            throw;
        }
        finally
        {
            // 在工作完成之前更新快取：等待這個刷新的呼叫端醒來時，快取已經是新的權杖
            lock (_gate)
            {
                if (token is not null)
                {
                    slot.Token = token;
                }

                slot.Refresh = null;
            }
        }
    }

    private async Task<OAuthAccessToken> RefreshCoreAsync(Entry entry, OAuthClientRegistration client, SecretId refreshToken, OAuthScopeKind kind)
    {
        OAuthProviderDescriptor descriptor = OAuthProviderDescriptor.For(client.Provider);
        string? unpersisted;
        lock (_gate)
        {
            unpersisted = entry.UnpersistedRefreshToken;
        }

        string current = unpersisted ?? ReadSecret(refreshToken, "refresh-token");
        List<KeyValuePair<string, string>> form = RefreshForm(descriptor, client, current, kind);

        // 到期時間從送出請求的時刻起算，寧可早一點刷新
        DateTimeOffset requestedAt = _time.GetUtcNow();
        bool additional = kind != OAuthScopeKind.Mail;
        OAuthTokenResponse response = await Endpoint.RequestTokenAsync(descriptor.TokenEndpointFor(client), form, CancellationToken.None, additional).ConfigureAwait(false);

        string? rotated = response.RefreshToken is { } issued && !string.Equals(issued, current, StringComparison.Ordinal) ? issued : null;
        if (rotated is not null || unpersisted is not null)
        {
            Persist(entry, refreshToken, rotated ?? current);
        }

        // 輪替得到的 refresh token 已經寫入；授予範圍的檢查在那之後，否則新的 refresh token 會遺失
        if (additional && !OAuthProtocol.GrantsAll(response.Scope, descriptor.ScopesFor(kind)))
        {
            throw new MailErrorException(new MailError(MailErrorReason.ScopeNotGranted, $"scope-missing; kind={kind}"));
        }

        return new OAuthAccessToken(response.AccessToken, requestedAt + (response.ExpiresIn ?? DefaultLifetime));
    }

    /// <summary>
    /// 以還沒保存的 refresh token（漸進同意剛取得的）刷新 <paramref name="kind"/> 的權杖，確認那個範圍確實授予；不讀寫快取與機密。
    /// </summary>
    /// <exception cref="MailErrorException">刷新失敗，或範圍沒有授予（<see cref="MailErrorReason.ScopeNotGranted"/>）。</exception>
    internal async Task<OAuthTokenResponse> RefreshWithAsync(OAuthClientRegistration client, string refreshTokenValue, OAuthScopeKind kind, CancellationToken cancellationToken)
    {
        OAuthProviderDescriptor descriptor = OAuthProviderDescriptor.For(client.Provider);
        bool additional = kind != OAuthScopeKind.Mail;
        OAuthTokenResponse response = await Endpoint.RequestTokenAsync(
            descriptor.TokenEndpointFor(client),
            RefreshForm(descriptor, client, refreshTokenValue, kind),
            cancellationToken,
            additional).ConfigureAwait(false);
        if (additional && !OAuthProtocol.GrantsAll(response.Scope, descriptor.ScopesFor(kind)))
        {
            throw new MailErrorException(new MailError(MailErrorReason.ScopeNotGranted, $"scope-missing; kind={kind}"));
        }

        return response;
    }

    private List<KeyValuePair<string, string>> RefreshForm(OAuthProviderDescriptor descriptor, OAuthClientRegistration client, string refreshTokenValue, OAuthScopeKind kind)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            new("grant_type", "refresh_token"),
            new("refresh_token", refreshTokenValue),
            new("client_id", client.ClientId),
        };
        if (descriptor.RequiresClientSecret)
        {
            SecretId clientSecret = client.ClientSecret
                ?? throw new MailErrorException(new MailError(MailErrorReason.ClientRegistrationInvalid, "client-secret-absent"));
            form.Add(new("client_secret", ReadSecret(clientSecret, "client-secret")));
        }

        if (descriptor.SendsScopeInTokenRequests)
        {
            form.Add(new("scope", descriptor.TokenScopeParameter(kind)));
        }

        return form;
    }

    /// <summary>以取代寫入新的 refresh token；失敗時留在記憶體中，本次執行繼續使用它，下一次刷新再試一次寫入。</summary>
    private void Persist(Entry entry, SecretId refreshToken, string value)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(refreshToken, out Entry? current) || !ReferenceEquals(current, entry))
            {
                // 刷新途中這個 refresh token 被丟掉了（重新授權或移除帳號），不得寫回它的機密
                return;
            }
        }

        try
        {
            _secrets.Replace(refreshToken, value);
            lock (_gate)
            {
                entry.UnpersistedRefreshToken = null;
            }

            RefreshTokenRotated(_logger, refreshToken.LogPrefix);
        }
#pragma warning disable CA1031 // 任何寫入失敗都不能讓新的權杖遺失：舊的 refresh token 在輪替後可能已經失效
        catch (Exception exception)
#pragma warning restore CA1031
        {
            lock (_gate)
            {
                entry.UnpersistedRefreshToken = value;
            }

            RotationNotPersisted(_logger, refreshToken.LogPrefix, exception.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Access token ({Kind}) of {Provider} refresh token {SecretPrefix} refreshed; it expires at {ExpiresAt}")]
    private static partial void AccessTokenRefreshed(ILogger logger, OAuthProvider provider, OAuthScopeKind kind, string secretPrefix, DateTimeOffset expiresAt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refreshing the access token ({Kind}) of {Provider} refresh token {SecretPrefix} failed: {Reason} ({Diagnostic})")]
    private static partial void RefreshFailed(ILogger logger, OAuthProvider provider, OAuthScopeKind kind, string secretPrefix, MailErrorReason reason, string diagnostic);

    [LoggerMessage(Level = LogLevel.Information, Message = "Rotated refresh token {SecretPrefix} saved")]
    private static partial void RefreshTokenRotated(ILogger logger, string secretPrefix);

    [LoggerMessage(Level = LogLevel.Error, Message = "Rotated refresh token {SecretPrefix} could not be saved ({ExceptionType}); the new token is kept in memory for this session and saving is retried at the next refresh")]
    private static partial void RotationNotPersisted(ILogger logger, string secretPrefix, string exceptionType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Access token of refresh token {SecretPrefix} was rejected by the server and discarded")]
    private static partial void AccessTokenRejected(ILogger logger, string secretPrefix);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} refresh token {SecretPrefix} revoked")]
    private static partial void Revoked(ILogger logger, OAuthProvider provider, string secretPrefix);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} has no revocation endpoint; refresh token {SecretPrefix} was not revoked")]
    private static partial void RevocationNotSupported(ILogger logger, OAuthProvider provider, string secretPrefix);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Revoking {Provider} refresh token {SecretPrefix} failed: {Reason} ({Diagnostic})")]
    private static partial void RevocationFailed(ILogger logger, OAuthProvider provider, string secretPrefix, MailErrorReason reason, string diagnostic);

    /// <summary>一個 refresh token 的快取狀態；欄位只在持有 <see cref="_gate"/> 時存取。</summary>
    private sealed class Entry
    {
        /// <summary>各種範圍的權杖與進行中的刷新。</summary>
        public Dictionary<OAuthScopeKind, Slot> Slots { get; } = [];

        /// <summary>最後開始的刷新；下一個刷新（任何種類）等它結束才送出。</summary>
        public Task Tail { get; set; } = Task.CompletedTask;

        /// <summary>輪替得到但寫入機密失敗的 refresh token；之後的刷新使用它，而不是機密中舊的值。</summary>
        public string? UnpersistedRefreshToken { get; set; }

        public Slot SlotFor(OAuthScopeKind kind)
        {
            if (!Slots.TryGetValue(kind, out Slot? slot))
            {
                slot = new Slot();
                Slots.Add(kind, slot);
            }

            return slot;
        }
    }

    /// <summary>一種範圍的快取；欄位只在持有 <see cref="_gate"/> 時存取。</summary>
    private sealed class Slot
    {
        public OAuthAccessToken? Token { get; set; }

        /// <summary>進行中的刷新；同一時間最多一個。</summary>
        public Task<OAuthAccessToken>? Refresh { get; set; }
    }
}
