using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MailDesk.Infrastructure.Dav;

/// <summary>
/// DAV 的 XML：讀取時禁止文件類型宣告（所以沒有外部實體，也沒有實體展開）、不解析任何外部資源，並限制字元數；
/// 本文在讀取之前已限制大小。請求本文以 UTF-8（不帶 BOM）輸出。
/// </summary>
internal static class DavXml
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>解析回應本文。</summary>
    /// <exception cref="DavException">不是合法的 XML 或含有文件類型宣告（<see cref="DavFailure.InvalidResponse"/>）。</exception>
    public static XDocument Parse(byte[] body, long maxCharacters)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = maxCharacters,
            MaxCharactersFromEntities = 1024,
        };

        try
        {
            using var stream = new MemoryStream(body, writable: false);
            using var reader = XmlReader.Create(stream, settings);
            return XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException)
        {
            // 例外的訊息可能引用回應的片段，不保留
            throw DavErrors.InvalidResponse("xml");
        }
    }

    /// <summary>
    /// 錯誤回應本文中 <c>DAV:error</c> 的第一個條件元素（例如 <c>valid-sync-token</c>、<c>no-uid-conflict</c>）；
    /// 本文不是這種形式時為 <see langword="null"/>。
    /// </summary>
    public static XName? ErrorCondition(byte[] body, long maxCharacters)
    {
        if (body.Length == 0)
        {
            return null;
        }

        try
        {
            XElement? root = Parse(body, maxCharacters).Root;
            return root?.Name == DavNames.Error ? root.Elements().FirstOrDefault()?.Name : null;
        }
        catch (DavException)
        {
            return null;
        }
    }

    public static byte[] Serialize(XElement element)
    {
        using var buffer = new MemoryStream();
        using (var writer = XmlWriter.Create(buffer, new XmlWriterSettings { Encoding = Utf8, Indent = false }))
        {
            new XDocument(new XDeclaration("1.0", "utf-8", null), element).Save(writer);
        }

        return buffer.ToArray();
    }

    /// <summary><c>propfind</c> 的本文：要求列出的屬性。</summary>
    public static XElement PropFind(IEnumerable<XName> properties) =>
        new(
            DavNames.PropFind,
            new XAttribute(XNamespace.Xmlns + "d", DavNames.Dav.NamespaceName),
            new XElement(DavNames.Prop, properties.Distinct().Select(name => new XElement(name))));

    /// <summary><c>sync-collection</c> 報告的本文；沒有權杖時送出空的權杖（初次完整列出）。</summary>
    public static XElement SyncCollection(string? token) =>
        new(
            DavNames.SyncCollection,
            new XAttribute(XNamespace.Xmlns + "d", DavNames.Dav.NamespaceName),
            new XElement(DavNames.SyncToken, token ?? string.Empty),
            new XElement(DavNames.SyncLevel, "1"),
            new XElement(DavNames.Prop, new XElement(DavNames.GetETag)));

    /// <summary>以網址清單讀取資源的報告本文。</summary>
    public static XElement Multiget(DavServiceProfile profile, IEnumerable<string> hrefs) =>
        new(
            profile.Multiget,
            new XAttribute(XNamespace.Xmlns + "d", DavNames.Dav.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "s", profile.Multiget.NamespaceName),
            new XElement(DavNames.Prop, new XElement(DavNames.GetETag), new XElement(profile.Data)),
            hrefs.Select(href => new XElement(DavNames.Href, href)));
}
