using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using MailDesk.Core.Reading;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Dav;

/// <summary>探索的起點是從哪裡來的。</summary>
public enum DavStartSource
{
    /// <summary>呼叫端提供的網址（供應者描述的端點或使用者輸入的網址）。</summary>
    Explicit,

    /// <summary>網域的 DNS 服務紀錄（有文字紀錄的 <c>path</c> 時使用它，否則使用目標主機上的固定探索路徑）。</summary>
    ServiceRecord,

    /// <summary>網域上的固定探索路徑（<c>/.well-known/carddav</c> 或 <c>/.well-known/caldav</c>）。</summary>
    WellKnown,
}

/// <summary>探索的輸入。</summary>
/// <param name="Kind">服務種類。</param>
/// <param name="Url">呼叫端提供的起點（只接受 https）；沒有時為 <see langword="null"/>。</param>
/// <param name="Domain">電子郵件位址的網域，用於 DNS 服務紀錄與固定探索路徑；沒有時為 <see langword="null"/>。</param>
public sealed record DavDiscoveryRequest(DavServiceKind Kind, Uri? Url, string? Domain)
{
    /// <summary>列出集合時要取得的屬性（<c>resourcetype</c> 一定會取得）。</summary>
    public IReadOnlyList<XName> CollectionProperties { get; init; } = [];

    /// <summary>
    /// 使用者確認過的主機：DNS 服務紀錄指向這台主機、而它與 <see cref="Domain"/> 不屬於同一個可註冊網域時，不再停下要求確認。
    /// 沒有時為 <see langword="null"/>。
    /// </summary>
    public string? ConfirmedHost { get; init; }
}

/// <summary>探索的結果。</summary>
/// <param name="Kind">服務種類。</param>
/// <param name="Source">成功的起點從哪裡來。</param>
/// <param name="Start">成功的起點；它決定服務的來源，之後以 <see cref="DavConnector.Open"/> 連線時傳入它。</param>
/// <param name="Principal">目前使用者的主體。</param>
/// <param name="Homes">首頁集合（屬於來源的）。</param>
/// <param name="Collections">首頁集合中這種服務的集合（屬於來源的）與要求的屬性；可以是空的。</param>
public sealed record DavDiscovery(
    DavServiceKind Kind,
    DavStartSource Source,
    Uri Start,
    Uri Principal,
    IReadOnlyList<Uri> Homes,
    IReadOnlyList<DavResponse> Collections)
{
    /// <summary>行事曆：主體的行事曆使用者位址（通常是 <c>mailto:</c>），原樣保留；通訊錄是空的。</summary>
    public IReadOnlyList<string> CalendarUserAddresses { get; init; } = [];

    /// <summary>行事曆：主體的排程寄件匣（屬於來源的）；沒有時為 <see langword="null"/>。</summary>
    public Uri? ScheduleOutbox { get; init; }
}

/// <summary>
/// 建立 DAV 連線與探索服務。每個連線有自己的 HTTP 處理常式：不自動轉址、不使用 Cookie、不送出系統的認證，
/// 憑證由作業系統驗證，失敗時只接受帳號放行的指紋。
/// </summary>
public sealed partial class DavConnector
{
    private readonly IDnsServiceLookup _dns;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private readonly DavOptions _options;
    private readonly Func<RemoteCertificateValidationCallback, HttpMessageHandler> _handlerFactory;

    /// <param name="dns">DNS 服務紀錄的查詢。</param>
    /// <param name="time">逾時與 <c>Retry-After</c> 的時間來源。</param>
    /// <param name="loggerFactory">日誌。</param>
    /// <param name="options">期限與大小上限；沒有時使用產品的預設值。</param>
    /// <param name="handlerFactory">
    /// 以憑證驗證的回呼建立 HTTP 處理常式；沒有時使用產品的處理常式。測試以它換成行程內的假伺服器（不經過 TLS）。
    /// </param>
    public DavConnector(
        IDnsServiceLookup dns,
        TimeProvider time,
        ILoggerFactory loggerFactory,
        DavOptions? options = null,
        Func<RemoteCertificateValidationCallback, HttpMessageHandler>? handlerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(dns);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _dns = dns;
        _time = time;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<DavConnector>();
        _options = options ?? new DavOptions();
        _handlerFactory = handlerFactory ?? CreateHandler;
    }

    /// <summary>
    /// 連線到一種服務。<paramref name="origin"/> 是探索成功的起點（<see cref="DavDiscovery.Start"/>）或服務中的任何網址：
    /// 它的可註冊網域（IP 位址時是位址本身）就是服務的來源，這個連線只對屬於來源的 https 網址送出請求。
    /// </summary>
    /// <param name="kind">服務種類。</param>
    /// <param name="origin">決定來源的網址。</param>
    /// <param name="authentication">驗證。</param>
    /// <param name="trustedCertificates">帳號放行的憑證指紋（64 個小寫十六進位字元）；沒有時只接受作業系統信任的憑證。</param>
    /// <exception cref="DavException"><paramref name="origin"/> 不是 https（<see cref="DavFailure.HttpsRequired"/>）。</exception>
    public DavClient Open(DavServiceKind kind, Uri origin, DavAuthentication authentication, IReadOnlyCollection<string>? trustedCertificates = null)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(authentication);
        DavOrigin scope = DavOrigin.Of(origin);
        var trust = new DavCertificateTrust(trustedCertificates ?? []);
        return new DavClient(
            DavServiceProfile.For(kind),
            scope,
            authentication,
            _handlerFactory(trust.Validate),
            trust,
            _options,
            _time,
            _loggerFactory.CreateLogger<DavClient>());
    }

    /// <summary>
    /// 探索服務。起點依序是：呼叫端提供的網址、網域的 DNS 服務紀錄（有文字紀錄的 <c>path</c> 時使用它）、網域上的固定探索路徑。
    /// 每個起點：<c>current-user-principal</c> → 主體的首頁集合（行事曆另取使用者位址與排程寄件匣）→ 以 <c>Depth: 1</c>
    /// 列出首頁中這種服務的集合。一個起點失敗時試下一個；帳密被拒或憑證不受信任時立即失敗（換起點不會改變結果）。
    /// 全部失敗時擲出第一個起點的失敗。
    /// </summary>
    /// <exception cref="ArgumentException">沒有網址也沒有網域。</exception>
    /// <exception cref="DavException">
    /// 呼叫端提供的網址不是 https（<see cref="DavFailure.HttpsRequired"/>，沒有送出任何請求）、帳密被拒、憑證不受信任，
    /// 或所有起點都失敗（無法連線、找不到服務等）。
    /// </exception>
    public async Task<DavDiscovery> DiscoverAsync(
        DavDiscoveryRequest request,
        DavAuthentication authentication,
        IReadOnlyCollection<string>? trustedCertificates,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(authentication);
        if (request.Url is null && string.IsNullOrWhiteSpace(request.Domain))
        {
            throw new ArgumentException("Discovery needs a URL or a domain.", nameof(request));
        }

        if (request.Url is { } url && !(url.IsAbsoluteUri && string.Equals(url.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)))
        {
            DiscoveryFailed(_logger, request.Kind, DavStartSource.Explicit, DavFailure.HttpsRequired);
            throw DavErrors.HttpsRequired();
        }

        DavServiceProfile profile = DavServiceProfile.For(request.Kind);
        DavException? first = null;
        await foreach ((DavStartSource source, Uri start) in StartsAsync(request, profile, cancellationToken))
        {
            // 在建立連線（送出帳密）之前停下；不放進下面的例外處理，否則會被當成這個起點失敗而改試下一個起點
            if (source == DavStartSource.ServiceRecord && NeedsConfirmation(start, request))
            {
                DiscoveryFailed(_logger, request.Kind, source, DavFailure.HostConfirmationRequired);
                throw DavErrors.HostConfirmationRequired(start.IdnHost);
            }

            try
            {
                using DavClient client = Open(request.Kind, start, authentication, trustedCertificates);
                DavDiscovery discovery = await DiscoverFromAsync(client, profile, source, start, request.CollectionProperties, cancellationToken);
                DiscoverySucceeded(_logger, request.Kind, source, discovery.Homes.Count, discovery.Collections.Count);
                return discovery;
            }
            catch (DavException ex)
            {
                DiscoveryFailed(_logger, request.Kind, source, ex.Failure);
                if (ex.Failure is DavFailure.CredentialRejected or DavFailure.CertificateUntrusted)
                {
                    throw;
                }

                first ??= ex;
            }
        }

        throw first ?? DavErrors.ServiceNotFound("no-start");
    }

    /// <summary>依序產生起點；DNS 只在需要時（前面的起點都失敗）才查詢。</summary>
    private async IAsyncEnumerable<(DavStartSource Source, Uri Start)> StartsAsync(
        DavDiscoveryRequest request,
        DavServiceProfile profile,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (request.Url is { } url)
        {
            yield return (DavStartSource.Explicit, url);
        }

        if (AsciiDomain(request.Domain) is not { } domain)
        {
            yield break;
        }

        string serviceName = profile.ServiceLabel + "." + domain;
        IReadOnlyList<DnsServiceRecord> records = await _dns.GetServiceRecordsAsync(serviceName, cancellationToken);
        DnsServiceRecord? record = records
            .Where(r => r.Port is > 0 and <= 65535 && AsciiDomain(r.Target) is not null)
            .OrderBy(r => r.Priority)
            .ThenByDescending(r => r.Weight)
            .FirstOrDefault();
        if (record is not null)
        {
            IReadOnlyList<string> texts = await _dns.GetTextRecordsAsync(serviceName, cancellationToken);
            string path = PathFrom(texts) ?? profile.WellKnownPath;
            if (Uri.TryCreate(string.Create(CultureInfo.InvariantCulture, $"https://{AsciiDomain(record.Target)}:{record.Port}{path}"), UriKind.Absolute, out Uri? start))
            {
                yield return (DavStartSource.ServiceRecord, start);
            }
        }

        if (Uri.TryCreate("https://" + domain + profile.WellKnownPath, UriKind.Absolute, out Uri? wellKnown))
        {
            yield return (DavStartSource.WellKnown, wellKnown);
        }
    }

    private static async Task<DavDiscovery> DiscoverFromAsync(
        DavClient client,
        DavServiceProfile profile,
        DavStartSource source,
        Uri start,
        IReadOnlyList<XName> collectionProperties,
        CancellationToken cancellationToken)
    {
        DavMultiStatus context = await client.PropfindAsync(start, 0, [DavNames.CurrentUserPrincipal], cancellationToken);

        // 伺服器沒有提供目前使用者的主體時，以起點（轉址之後）當作主體
        Uri principal = context.First?.Hrefs(DavNames.CurrentUserPrincipal) is [{ } current, ..] ? current : context.RequestUri;
        if (!client.Allows(principal))
        {
            throw DavErrors.OutsideOrigin();
        }

        DavMultiStatus principalStatus = await client.PropfindAsync(principal, 0, profile.PrincipalProperties, cancellationToken);
        DavResponse? me = principalStatus.Find(principal) ?? principalStatus.First;
        Uri[] homes = [.. (me?.Hrefs(profile.HomeSet) ?? []).Where(client.Allows).DistinctBy(home => home.AbsoluteUri)];
        if (homes.Length == 0)
        {
            throw DavErrors.ServiceNotFound("no-home");
        }

        var collections = new List<DavResponse>();
        foreach (Uri home in homes)
        {
            foreach (DavResponse collection in await client.ListCollectionsAsync(home, collectionProperties, cancellationToken))
            {
                if (!collections.Any(c => DavHref.Same(c.Href, collection.Href)))
                {
                    collections.Add(collection);
                }
            }
        }

        var discovery = new DavDiscovery(profile.Kind, source, start, principal, homes, collections);
        if (profile.Kind != DavServiceKind.CalDav || me is null)
        {
            return discovery;
        }

        string[] addresses = me.Properties.TryGetValue(DavNames.CalendarUserAddressSet, out XElement? set)
            ? [.. set.Elements(DavNames.Href).Select(href => href.Value.Trim()).Where(value => value.Length > 0)]
            : [];
        Uri? outbox = me.Hrefs(DavNames.ScheduleOutboxUrl).FirstOrDefault(client.Allows);
        return discovery with { CalendarUserAddresses = addresses, ScheduleOutbox = outbox };
    }

    /// <summary>
    /// DNS 服務紀錄的起點需要使用者確認：它的主機與電子郵件的網域不屬於同一個可註冊網域，而且不是使用者確認過的主機。
    /// </summary>
    private static bool NeedsConfirmation(Uri start, DavDiscoveryRequest request)
    {
        string host = start.IdnHost;
        if (AsciiDomain(request.Domain) is { } domain && string.Equals(RegistrableDomains.Of(host), RegistrableDomains.Of(domain), StringComparison.Ordinal))
        {
            return false;
        }

        return !string.Equals(AsciiDomain(request.ConfirmedHost), host, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>文字紀錄中的 <c>path=</c>；必須是絕對路徑，否則不使用。</summary>
    private static string? PathFrom(IReadOnlyList<string> texts)
    {
        foreach (string text in texts)
        {
            if (text.StartsWith("path=", StringComparison.OrdinalIgnoreCase) && text[5..].Trim() is { Length: > 0 } path && path.StartsWith('/'))
            {
                return path;
            }
        }

        return null;
    }

    /// <summary>網域的 ASCII 形式（去掉前後空白與結尾的點、國際化網域轉為 punycode）；不是合法的主機名稱時為 <see langword="null"/>。</summary>
    private static string? AsciiDomain(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
        {
            return null;
        }

        string trimmed = domain.Trim().TrimEnd('.');
        try
        {
            string ascii = new IdnMapping().GetAscii(trimmed).ToLowerInvariant();
            return Uri.CheckHostName(ascii) == UriHostNameType.Dns ? ascii : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static SocketsHttpHandler CreateHandler(RemoteCertificateValidationCallback validate) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        Credentials = null,
        PreAuthenticate = false,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        MaxConnectionsPerServer = 2,
        SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = validate },
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "DAV discovery ({Kind}) succeeded from {Source}: {Homes} home sets, {Collections} collections")]
    private static partial void DiscoverySucceeded(ILogger logger, DavServiceKind kind, DavStartSource source, int homes, int collections);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DAV discovery ({Kind}) from {Source} failed: {Failure}")]
    private static partial void DiscoveryFailed(ILogger logger, DavServiceKind kind, DavStartSource source, DavFailure failure);
}
