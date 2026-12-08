using System.Xml.Linq;
using MailDesk.Infrastructure.Dav;

namespace MailDesk.Infrastructure.Contacts.CardDav;

/// <summary>伺服器上的一本通訊錄（一個 CardDAV 集合）與它的屬性。</summary>
/// <param name="Href">集合的網址（正規化的絕對網址）。</param>
/// <param name="DisplayName">伺服器的 <c>displayname</c>；沒有時為 <see langword="null"/>（名稱由呼叫端決定替代的顯示）。</param>
/// <param name="Description">伺服器的說明；沒有時為 <see langword="null"/>。</param>
/// <param name="CTag">目前的 <c>getctag</c>；伺服器沒有提供時為 <see langword="null"/>。</param>
/// <param name="SyncToken">伺服器目前的同步權杖（屬性）；伺服器沒有提供時為 <see langword="null"/>。</param>
/// <param name="VCardVersion">新卡片使用的 vCard 版本：伺服器的 <c>supported-address-data</c> 有 4.0 時是 <c>4.0</c>，否則 <c>3.0</c>。</param>
/// <param name="ReadOnly">伺服器回報目前使用者沒有寫入的權限（<c>current-user-privilege-set</c> 沒有 <c>write</c> 也沒有 <c>all</c>）。</param>
/// <param name="SupportsSyncCollection">伺服器的 <c>supported-report-set</c> 列出同步報告，或沒有提供這個屬性（先嘗試，不支援時同步會回報）。</param>
public sealed record CardDavAddressBook(
    Uri Href,
    string? DisplayName,
    string? Description,
    string? CTag,
    string? SyncToken,
    string VCardVersion,
    bool ReadOnly,
    bool SupportsSyncCollection)
{
    /// <summary>列出通訊錄時要取得的屬性。</summary>
    public static IReadOnlyList<XName> Properties { get; } =
    [
        DavNames.ResourceType,
        DavNames.DisplayName,
        DavNames.AddressBookDescription,
        DavNames.GetCTag,
        DavNames.SyncToken,
        DavNames.SupportedAddressData,
        DavNames.CurrentUserPrivilegeSet,
        DavNames.SupportedReportSet,
    ];

    /// <summary>以列出集合的回應建立。</summary>
    public static CardDavAddressBook From(DavResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        bool vCard4 = response.Properties.TryGetValue(DavNames.SupportedAddressData, out XElement? data)
            && data.Elements(DavNames.AddressDataType).Any(type =>
                string.Equals((string?)type.Attribute("version"), "4.0", StringComparison.Ordinal)
                && ((string?)type.Attribute("content-type") ?? "text/vcard").StartsWith("text/vcard", StringComparison.OrdinalIgnoreCase));
        bool writable = response.HasPrivilege(DavNames.Write) is not false || response.HasPrivilege(DavNames.All) is true;
        return new CardDavAddressBook(
            response.Href,
            response.Text(DavNames.DisplayName),
            response.Text(DavNames.AddressBookDescription),
            response.Text(DavNames.GetCTag),
            response.Text(DavNames.SyncToken),
            vCard4 ? "4.0" : "3.0",
            ReadOnly: !writable,
            SupportsSyncCollection: response.SupportsReport(DavNames.SyncCollection) is not false);
    }
}
