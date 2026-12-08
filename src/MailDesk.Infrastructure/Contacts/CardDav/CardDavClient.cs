using MailDesk.Infrastructure.Dav;

namespace MailDesk.Infrastructure.Contacts.CardDav;

/// <summary>CardDAV 的探索結果：服務（起點、主體、首頁）與找到的通訊錄。</summary>
/// <param name="Service">核心的探索結果；之後以 <see cref="CardDavService.Open"/> 連線時傳入 <see cref="DavDiscovery.Start"/>。</param>
/// <param name="AddressBooks">首頁集合中的通訊錄；可以是空的。</param>
public sealed record CardDavDiscovery(DavDiscovery Service, IReadOnlyList<CardDavAddressBook> AddressBooks);

/// <summary>
/// CardDAV 服務：探索帳號的通訊錄服務，並建立連線。vCard 的內容以字串進出，這裡不解析。
/// </summary>
public sealed class CardDavService
{
    private readonly DavConnector _connector;

    public CardDavService(DavConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        _connector = connector;
    }

    /// <summary>
    /// 探索通訊錄服務並列出通訊錄。起點依序是 <paramref name="url"/>（供應者描述的端點或使用者輸入的 https 網址）、
    /// <paramref name="emailDomain"/> 的 <c>_carddavs._tcp</c> 服務紀錄、<c>https://網域/.well-known/carddav</c>。
    /// </summary>
    /// <exception cref="DavException">見 <see cref="DavConnector.DiscoverAsync"/>。</exception>
    public async Task<CardDavDiscovery> DiscoverAsync(
        Uri? url,
        string? emailDomain,
        DavAuthentication authentication,
        IReadOnlyCollection<string>? trustedCertificates,
        CancellationToken cancellationToken = default)
    {
        DavDiscovery discovery = await _connector.DiscoverAsync(
            new DavDiscoveryRequest(DavServiceKind.CardDav, url, emailDomain) { CollectionProperties = CardDavAddressBook.Properties },
            authentication,
            trustedCertificates,
            cancellationToken);
        return new CardDavDiscovery(discovery, [.. discovery.Collections.Select(CardDavAddressBook.From)]);
    }

    /// <summary>
    /// 連線到通訊錄服務。<paramref name="origin"/> 是探索的起點（<see cref="DavDiscovery.Start"/>）或服務中的任何網址，
    /// 它決定可以送出帳密的來源。
    /// </summary>
    /// <exception cref="DavException"><paramref name="origin"/> 不是 https。</exception>
    public CardDavClient Open(Uri origin, DavAuthentication authentication, IReadOnlyCollection<string>? trustedCertificates = null) =>
        new(_connector.Open(DavServiceKind.CardDav, origin, authentication, trustedCertificates));
}

/// <summary>
/// 一個帳號的 CardDAV 連線：列出通訊錄、取得一本通訊錄的變更、分批讀取、讀取、建立、修改與刪除 vCard。
/// 錯誤與結果的分類見 <see cref="DavClient"/>。用完釋放。
/// </summary>
public sealed class CardDavClient : IDisposable
{
    /// <summary>以網址清單讀取時每批的數量。</summary>
    public const int MultigetBatchSize = 100;

    private readonly DavClient _dav;

    internal CardDavClient(DavClient dav)
    {
        _dav = dav;
    }

    /// <summary>新 vCard 資源的名稱（<c>&lt;UUID&gt;.vcf</c>，密碼學等級的亂數）。</summary>
    public static string NewResourceName() => DavResourceNames.Create(DavServiceKind.CardDav);

    /// <summary>列出首頁集合中的通訊錄與它們的屬性（用於偵測新增與消失的通訊錄）。</summary>
    /// <exception cref="DavException">見 <see cref="DavClient.ListCollectionsAsync"/>。</exception>
    public async Task<IReadOnlyList<CardDavAddressBook>> ListAddressBooksAsync(Uri home, CancellationToken cancellationToken = default) =>
        [.. (await _dav.ListCollectionsAsync(home, CardDavAddressBook.Properties, cancellationToken)).Select(CardDavAddressBook.From)];

    /// <summary>一本通訊錄從上次同步之後的變更。</summary>
    /// <exception cref="DavException">見 <see cref="DavClient.GetChangesAsync"/>。</exception>
    public Task<DavChanges> GetChangesAsync(DavCollectionState state, IReadOnlyDictionary<Uri, string> knownETags, CancellationToken cancellationToken = default) =>
        _dav.GetChangesAsync(state, knownETags, cancellationToken);

    /// <summary>以 <c>addressbook-multiget</c> 每批 <see cref="MultigetBatchSize"/> 張分批讀取 vCard。</summary>
    /// <exception cref="DavException">見 <see cref="DavClient.FetchAsync"/>。</exception>
    public IAsyncEnumerable<IReadOnlyList<DavFetchedResource>> FetchAsync(Uri addressBook, IReadOnlyList<Uri> hrefs, CancellationToken cancellationToken = default) =>
        _dav.FetchAsync(addressBook, hrefs, MultigetBatchSize, cancellationToken);

    /// <summary>讀取一張 vCard。</summary>
    public Task<DavResourceResult> GetAsync(Uri href, CancellationToken cancellationToken = default) =>
        _dav.GetAsync(href, cancellationToken);

    /// <summary>在通訊錄中建立一張 vCard（<c>If-None-Match: *</c>）；名稱以 <see cref="NewResourceName"/> 產生。</summary>
    public Task<DavResourceResult> CreateAsync(Uri addressBook, string resourceName, string vCard, CancellationToken cancellationToken = default) =>
        _dav.CreateAsync(addressBook, resourceName, vCard, cancellationToken);

    /// <summary>修改一張 vCard（<c>If-Match</c>）。</summary>
    public Task<DavResourceResult> UpdateAsync(Uri href, string etag, string vCard, CancellationToken cancellationToken = default) =>
        _dav.UpdateAsync(href, etag, vCard, cancellationToken);

    /// <summary>刪除一張 vCard（<c>If-Match</c>）。</summary>
    public Task<DavResourceResult> DeleteAsync(Uri href, string etag, CancellationToken cancellationToken = default) =>
        _dav.DeleteAsync(href, etag, cancellationToken);

    public void Dispose() => _dav.Dispose();
}
