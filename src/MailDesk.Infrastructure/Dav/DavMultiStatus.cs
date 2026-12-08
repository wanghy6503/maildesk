using System.Globalization;
using System.Xml.Linq;

namespace MailDesk.Infrastructure.Dav;

/// <summary>
/// 一個 <c>multistatus</c> 回應。所有網址都以回應它的請求網址（轉址之後的網址）為基底解析成正規化的絕對網址。
/// </summary>
public sealed class DavMultiStatus
{
    private DavMultiStatus(Uri requestUri, IReadOnlyList<DavResponse> responses, string? syncToken)
    {
        RequestUri = requestUri;
        Responses = responses;
        SyncToken = syncToken;
    }

    /// <summary>回應這份結果的網址（轉址之後）。</summary>
    public Uri RequestUri { get; }

    public IReadOnlyList<DavResponse> Responses { get; }

    /// <summary>第一個回應；沒有任何回應時為 <see langword="null"/>。</summary>
    public DavResponse? First => Responses.Count > 0 ? Responses[0] : null;

    /// <summary>整份回應的 <c>sync-token</c>（同步報告的新權杖）；沒有時為 <see langword="null"/>。</summary>
    public string? SyncToken { get; }

    /// <summary><paramref name="href"/> 的回應；沒有時為 <see langword="null"/>。集合結尾的斜線不計。</summary>
    public DavResponse? Find(Uri href)
    {
        ArgumentNullException.ThrowIfNull(href);
        return Responses.FirstOrDefault(response => DavHref.Same(response.Href, href));
    }

    /// <exception cref="DavException">根元素不是 <c>multistatus</c>（<see cref="DavFailure.InvalidResponse"/>）。</exception>
    internal static DavMultiStatus Parse(XDocument document, Uri requestUri)
    {
        XElement root = document.Root is { } element && element.Name == DavNames.MultiStatus
            ? element
            : throw DavErrors.InvalidResponse("not-multistatus");

        var responses = new List<DavResponse>();
        foreach (XElement response in root.Elements(DavNames.Response))
        {
            if (DavResponse.Parse(response, requestUri) is { } parsed)
            {
                responses.Add(parsed);
            }
        }

        string? syncToken = NonEmpty(root.Element(DavNames.SyncToken)?.Value);
        return new DavMultiStatus(requestUri, responses, syncToken);
    }

    /// <summary><c>HTTP/1.1 200 OK</c> 形式的狀態行中的狀態碼；無法解讀時為 <see langword="null"/>。</summary>
    internal static int? ParseStatus(string? line)
    {
        if (line is null)
        {
            return null;
        }

        string[] parts = line.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int status) ? status : null;
    }

    internal static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// <c>multistatus</c> 中的一個 <c>response</c>：資源的網址、整體的狀態（例如同步報告中已刪除的資源是 404），
/// 以及成功取得（2xx）的屬性。取得失敗的屬性（例如伺服器沒有的屬性回 404）不在 <see cref="Properties"/> 中。
/// </summary>
public sealed class DavResponse
{
    private readonly Uri _baseUri;

    private DavResponse(Uri href, int? status, IReadOnlyDictionary<XName, XElement> properties, Uri baseUri)
    {
        Href = href;
        Status = status;
        Properties = properties;
        _baseUri = baseUri;
    }

    /// <summary>資源的網址（正規化的絕對網址）。</summary>
    public Uri Href { get; }

    /// <summary>整體的狀態碼（<c>response</c> 直接帶的 <c>status</c>）；只有 <c>propstat</c> 時為 <see langword="null"/>。</summary>
    public int? Status { get; }

    /// <summary>成功取得的屬性，以元素名稱為鍵。</summary>
    public IReadOnlyDictionary<XName, XElement> Properties { get; }

    /// <summary>屬性的文字（去掉前後空白）；沒有或空白時為 <see langword="null"/>。</summary>
    public string? Text(XName property) =>
        Properties.TryGetValue(property, out XElement? element) ? DavMultiStatus.NonEmpty(element.Value) : null;

    /// <summary>屬性中 <c>href</c> 子元素指向的網址，以回應的請求網址為基底解析；沒有時是空的。不檢查來源。</summary>
    public IReadOnlyList<Uri> Hrefs(XName property) =>
        Properties.TryGetValue(property, out XElement? element)
            ? [.. element.Elements(DavNames.Href).Select(href => DavHref.Resolve(_baseUri, href.Value)).OfType<Uri>()]
            : [];

    /// <summary><c>resourcetype</c> 含有 <paramref name="type"/>。</summary>
    public bool HasResourceType(XName type) =>
        Properties.TryGetValue(DavNames.ResourceType, out XElement? element) && element.Element(type) is not null;

    /// <summary><c>current-user-privilege-set</c> 含有 <paramref name="privilege"/>；屬性不存在時為 <see langword="null"/>。</summary>
    public bool? HasPrivilege(XName privilege) =>
        Properties.TryGetValue(DavNames.CurrentUserPrivilegeSet, out XElement? element)
            ? element.Elements(DavNames.Privilege).Any(p => p.Element(privilege) is not null)
            : null;

    /// <summary><c>supported-report-set</c> 含有 <paramref name="report"/>；屬性不存在時為 <see langword="null"/>。</summary>
    public bool? SupportsReport(XName report) =>
        Properties.TryGetValue(DavNames.SupportedReportSet, out XElement? element)
            ? element.Elements(DavNames.SupportedReport).Any(s => s.Element(DavNames.Report)?.Element(report) is not null)
            : null;

    internal static DavResponse? Parse(XElement response, Uri baseUri)
    {
        Uri? href = DavHref.Resolve(baseUri, response.Element(DavNames.Href)?.Value);
        if (href is null)
        {
            return null;
        }

        int? status = DavMultiStatus.ParseStatus(response.Element(DavNames.Status)?.Value);
        var properties = new Dictionary<XName, XElement>();
        foreach (XElement propStat in response.Elements(DavNames.PropStat))
        {
            if (DavMultiStatus.ParseStatus(propStat.Element(DavNames.Status)?.Value) is not (>= 200 and < 300))
            {
                continue;
            }

            foreach (XElement property in propStat.Element(DavNames.Prop)?.Elements() ?? [])
            {
                properties.TryAdd(property.Name, property);
            }
        }

        return new DavResponse(href, status, properties, baseUri);
    }
}
