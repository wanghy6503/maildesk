using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Search;

/// <summary>位置的種類。</summary>
public enum SearchLocationKind
{
    /// <summary>伺服器上的資料夾：郵件在其中有副本。</summary>
    Folder,

    /// <summary>使用標籤的帳號中的標籤：郵件帶有它。</summary>
    Label,

    /// <summary>只存在本機的檢視集合（星號、所有郵件）。</summary>
    View,
}

/// <summary><c>in:</c>、<c>label:</c> 可以使用的角色名稱。</summary>
public enum SearchLocationRole
{
    Inbox,
    Sent,
    Drafts,

    /// <summary>封存；使用標籤的帳號的所有郵件資料夾也以這個角色呈現。</summary>
    Archive,
    Trash,
    Spam,

    /// <summary>帳號的星號檢視。</summary>
    Starred,

    /// <summary>帳號的所有郵件檢視。</summary>
    All,
}

/// <summary>一個可以成為 <c>in:</c> 對象的集合。</summary>
/// <param name="Id">集合的識別碼。</param>
/// <param name="Account">所屬帳號。</param>
/// <param name="Kind">種類。</param>
/// <param name="Role">角色；一般的資料夾與標籤為 <see langword="null"/>。</param>
/// <param name="Path">伺服器上的完整路徑；檢視集合是它的內部名稱。</param>
/// <param name="DisplayName">顯示名稱：有角色時是角色在介面語言的名稱，否則是路徑的最後一段。</param>
public sealed record SearchLocation(FolderId Id, AccountId Account, SearchLocationKind Kind, SearchLocationRole? Role, string Path, string DisplayName);

/// <summary>把 <c>in:</c>、<c>label:</c> 的值解析為集合。</summary>
public interface ISearchLocationResolver
{
    /// <summary>
    /// 值對到的集合：依序比對角色名稱、完整路徑、顯示名稱，第一個有結果的比對方式決定結果；
    /// 同一種比對方式對到多個集合（例如兩個帳號都有同名的資料夾）時是它們的聯集。對不到任何集合時是空的清單。
    /// </summary>
    IReadOnlyList<SearchLocation> Resolve(string value);
}

/// <summary>
/// 以一份集合清單解析 <c>in:</c>、<c>label:</c> 的值。角色名稱接受英文的正規名稱
/// （<c>inbox</c>、<c>sent</c>、<c>drafts</c>、<c>archive</c>、<c>trash</c>、<c>spam</c>、<c>starred</c>、<c>all</c>）
/// 與呼叫端提供的介面語言名稱；角色名稱、路徑與顯示名稱都不分大小寫，值前後的空白不計。
/// </summary>
public sealed class SearchLocationCatalog : ISearchLocationResolver
{
    private static readonly Dictionary<string, SearchLocationRole> Canonical = new(StringComparer.OrdinalIgnoreCase)
    {
        ["inbox"] = SearchLocationRole.Inbox,
        ["sent"] = SearchLocationRole.Sent,
        ["drafts"] = SearchLocationRole.Drafts,
        ["archive"] = SearchLocationRole.Archive,
        ["trash"] = SearchLocationRole.Trash,
        ["spam"] = SearchLocationRole.Spam,
        ["starred"] = SearchLocationRole.Starred,
        ["all"] = SearchLocationRole.All,
    };

    private readonly Dictionary<string, SearchLocationRole> _roleNames;

    /// <param name="locations">所有的集合。</param>
    /// <param name="localizedRoleNames">
    /// 介面語言的角色名稱（例如「收件匣」對到 <see cref="SearchLocationRole.Inbox"/>）；與英文的正規名稱相同的名稱以正規名稱為準。
    /// </param>
    public SearchLocationCatalog(IEnumerable<SearchLocation> locations, IEnumerable<KeyValuePair<string, SearchLocationRole>>? localizedRoleNames = null)
    {
        ArgumentNullException.ThrowIfNull(locations);
        Locations = [.. locations];
        _roleNames = new Dictionary<string, SearchLocationRole>(Canonical, StringComparer.OrdinalIgnoreCase);
        foreach ((string name, SearchLocationRole role) in localizedRoleNames ?? [])
        {
            string key = name.Trim();
            if (key.Length > 0)
            {
                _roleNames.TryAdd(key, role);
            }
        }
    }

    /// <summary>英文的正規角色名稱，小寫。</summary>
    public static IReadOnlyCollection<string> CanonicalRoleNames => Canonical.Keys;

    public IReadOnlyList<SearchLocation> Locations { get; }

    /// <summary>角色名稱對應的角色（英文的正規名稱或介面語言的名稱，不分大小寫）。</summary>
    public bool TryGetRole(string name, out SearchLocationRole role)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _roleNames.TryGetValue(name.Trim(), out role);
    }

    /// <inheritdoc />
    /// <remarks>值是角色名稱、但沒有任何集合有這個角色時，繼續以路徑與顯示名稱比對。</remarks>
    public IReadOnlyList<SearchLocation> Resolve(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string key = value.Trim();
        if (key.Length == 0)
        {
            return [];
        }

        if (_roleNames.TryGetValue(key, out SearchLocationRole role))
        {
            List<SearchLocation> byRole = [.. Locations.Where(l => l.Role == role)];
            if (byRole.Count > 0)
            {
                return byRole;
            }
        }

        List<SearchLocation> byPath = [.. Locations.Where(l => l.Path.Equals(key, StringComparison.OrdinalIgnoreCase))];
        if (byPath.Count > 0)
        {
            return byPath;
        }

        return [.. Locations.Where(l => l.DisplayName.Equals(key, StringComparison.OrdinalIgnoreCase))];
    }
}
