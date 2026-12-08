using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Calendar.Sync;

/// <summary>
/// Google 帳號行事曆授權範圍的 access token。漸進同意、權杖的快取與刷新由 OAuth 的實作負責；
/// 行事曆的權杖與郵件的權杖是不同的授權範圍，分別快取。
/// </summary>
public interface ICalendarAccessTokens
{
    /// <summary>目前可用的 access token；帳號還沒有授予行事曆的範圍時為 <see langword="null"/>。</summary>
    ValueTask<string?> GetAsync(AccountId account, CancellationToken cancellationToken);

    /// <summary>伺服器拒絕了這個權杖：丟棄快取，下一次取得時刷新。</summary>
    void Reject(AccountId account, string accessToken);
}

/// <summary>連線到帳號的行事曆服務需要的資料；無法連線時 <see cref="Failure"/> 說明原因。</summary>
/// <param name="Provider">供應者（能力描述與擁有者的判斷依它）。</param>
/// <param name="Address">帳號的位址。</param>
/// <param name="Endpoint">供應者描述的探索起點（Google 是主體的網址）；沒有時為 <see langword="null"/>。</param>
/// <param name="Authentication">驗證；無法連線時為 <see langword="null"/>。</param>
/// <param name="TrustedCertificates">帳號放行的憑證指紋。</param>
public sealed record CalendarAccountConnection(
    CalendarProvider Provider,
    string Address,
    Uri? Endpoint,
    DavAuthentication? Authentication,
    IReadOnlyCollection<string> TrustedCertificates)
{
    /// <summary>無法連線的原因；可以連線時為 <see langword="null"/>。</summary>
    public CalendarEnableOutcome? Failure { get; init; }

    /// <summary>電子郵件位址的網域，供 DNS 服務紀錄與固定的探索路徑使用。</summary>
    public string? Domain => Address.LastIndexOf('@') is var at and > 0 && at < Address.Length - 1 ? Address[(at + 1)..] : null;

    public static CalendarAccountConnection Unavailable(CalendarEnableOutcome failure, string address = "") =>
        new(CalendarProvider.Generic, address, null, null, []) { Failure = failure };
}

/// <summary>取得帳號連線到行事曆服務需要的資料。</summary>
public interface ICalendarAccountAccess
{
    Task<CalendarAccountConnection> GetAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>伺服器拒絕了這個帳號的權杖（只有以 Bearer 驗證的帳號有作用）。</summary>
    void RejectToken(AccountId account);

    /// <summary>
    /// 帳號以 access token（Bearer）驗證：權杖被拒時丟棄快取、立即以新的權杖重試一次，這次不計入帳密被拒的重試。
    /// 以密碼驗證的帳號為否。
    /// </summary>
    bool UsesAccessToken(AccountId account) => false;
}

/// <summary>
/// 以帳號的資料與連線設定決定行事曆的連線：密碼類帳號沿用收信的使用者名稱與密碼（Basic），以供應者描述的 CalDAV 端點或探索；
/// Google 帳號以行事曆授權範圍的 access token（Bearer）連到 Google 的 CalDAV 端點；Microsoft 帳號與本機封存不支援。
/// 收信伺服器放行的憑證也適用於行事曆服務。
/// </summary>
public sealed class CalendarAccountAccess : ICalendarAccountAccess
{
    private readonly IStorageReader _reader;
    private readonly IAccountSettingsStore _settings;
    private readonly ISecretStore _secrets;
    private readonly ICalendarAccessTokens? _tokens;
    private readonly Lock _gate = new();
    private readonly Dictionary<long, string> _issued = [];
    private readonly HashSet<long> _bearer = [];

    public CalendarAccountAccess(IStorageReader reader, IAccountSettingsStore settings, ISecretStore secrets, ICalendarAccessTokens? tokens = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(secrets);
        _reader = reader;
        _settings = settings;
        _secrets = secrets;
        _tokens = tokens;
    }

    public async Task<CalendarAccountConnection> GetAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        AccountRow? facts = await _reader.ReadAsync(
            (connection, transaction) => connection.QuerySingleOrDefault<AccountRow>(
                "SELECT address AS Address, provider AS Provider, kind AS Kind FROM account WHERE id = @Id",
                new { Id = account.Value },
                transaction),
            cancellationToken).ConfigureAwait(false);
        if (facts is null)
        {
            return CalendarAccountConnection.Unavailable(CalendarEnableOutcome.AccountUnavailable);
        }

        if (facts.Kind != "server" || facts.Provider == "microsoft")
        {
            return CalendarAccountConnection.Unavailable(CalendarEnableOutcome.NotSupported, facts.Address);
        }

        AccountSettingsReadResult read = await _settings.ReadAsync(account, cancellationToken).ConfigureAwait(false);
        if (!read.IsLoaded)
        {
            return CalendarAccountConnection.Unavailable(CalendarEnableOutcome.AccountUnavailable, facts.Address);
        }

        ServerSettings incoming = read.Settings.Incoming;
        string[] trusted = incoming.PinnedCertificate is { } pinned ? [pinned] : [];
        if (incoming.Authentication == AuthenticationMethod.OAuth2)
        {
            return read.Settings.OAuthClient?.Provider == OAuthProvider.Google
                ? Google(account, facts.Address, trusted)
                : CalendarAccountConnection.Unavailable(CalendarEnableOutcome.NotSupported, facts.Address);
        }

        if (_secrets.Read(incoming.Secret) is not SecretFound password)
        {
            return CalendarAccountConnection.Unavailable(CalendarEnableOutcome.AuthorizationRequired, facts.Address);
        }

        MailProviderDescriptor? descriptor = Descriptor(facts.Address);
        CalendarProvider provider = descriptor?.Id switch
        {
            "icloud" => CalendarProvider.ICloud,
            "yahoo" => CalendarProvider.Yahoo,
            _ => CalendarProvider.Generic,
        };
        return new CalendarAccountConnection(provider, facts.Address, descriptor?.CalendarServer, DavAuthentication.Basic(incoming.UserName, password.Value), trusted);
    }

    public bool UsesAccessToken(AccountId account)
    {
        lock (_gate)
        {
            return _bearer.Contains(account.Value);
        }
    }

    public void RejectToken(AccountId account)
    {
        string? token;
        lock (_gate)
        {
            _issued.Remove(account.Value, out token);
        }

        if (token is not null)
        {
            _tokens?.Reject(account, token);
        }
    }

    /// <summary>Google 的主體網址：CalDAV 端點加上行事曆的識別碼（主要行事曆是帳號的位址）與 <c>user</c>。</summary>
    internal static Uri GooglePrincipal(string address) =>
        new(MailProviders.Google.CalendarServer!, Uri.EscapeDataString(address) + "/user");

    private CalendarAccountConnection Google(AccountId account, string address, string[] trusted)
    {
        if (_tokens is null)
        {
            return CalendarAccountConnection.Unavailable(CalendarEnableOutcome.AuthorizationRequired, address);
        }

        lock (_gate)
        {
            _bearer.Add(account.Value);
        }

        DavAuthentication bearer = DavAuthentication.Bearer(async cancellationToken =>
        {
            string token = await _tokens.GetAsync(account, cancellationToken).ConfigureAwait(false)
                ?? throw new DavException(DavFailure.CredentialRejected, new MailError(MailErrorReason.ScopeNotGranted, "calendar-scope"));
            lock (_gate)
            {
                _issued[account.Value] = token;
            }

            return token;
        });
        return new CalendarAccountConnection(CalendarProvider.Google, address, GooglePrincipal(address), bearer, trusted);
    }

    private static MailProviderDescriptor? Descriptor(string address)
    {
        int at = address.LastIndexOf('@');
        return at > 0 && at < address.Length - 1 ? MailProviders.FindByDomain(address[(at + 1)..].Trim().ToLowerInvariant()) : null;
    }

    private sealed record AccountRow(string Address, string? Provider, string Kind);
}
