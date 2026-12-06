using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using SearchQuery = MailKit.Search.SearchQuery;

namespace MailDesk.Infrastructure.RemoteSearch;

/// <summary>遠端查詢的寫法：一般的 IMAP <c>SEARCH</c>，或使用標籤的帳號（Gmail）的 <c>X-GM-RAW</c>。</summary>
public enum RemoteSearchDialect
{
    Imap,
    Gmail,
}

/// <summary>要做遠端搜尋的帳號。</summary>
/// <param name="Id">帳號。</param>
/// <param name="Address">電子郵件位址（<c>account:</c> 比對）。</param>
/// <param name="Name">帳號名稱（<c>account:</c> 比對）。</param>
/// <param name="UsesLabels">帳號使用標籤：查詢寫成 <c>X-GM-RAW</c>，標籤與星號寫成運算子。</param>
public sealed record RemoteSearchAccount(AccountId Id, string Address, string Name, bool UsesLabels);

/// <summary>帳號的一個被同步而且已有同步檢查點的資料夾。</summary>
/// <param name="Id">集合的識別碼。</param>
/// <param name="Path">伺服器上的完整名稱。</param>
/// <param name="Role">角色。</param>
public sealed record RemoteSearchFolder(FolderId Id, string Path, CollectionRole Role);

/// <summary>規劃的結果。</summary>
public enum RemoteSearchPlanOutcome
{
    /// <summary>在 <see cref="RemoteSearchPlan.Folders"/> 的每個資料夾各送出一個 <c>UID SEARCH</c>。</summary>
    Search,

    /// <summary>化簡後的查詢沒有不在否定之下的文字或欄位條件（只有位置、狀態、時間、大小），由本機回答，不送出。</summary>
    LocalConditionsOnly,

    /// <summary>
    /// 帳號不在檢視的範圍內，或查詢不可能符合它的任何郵件（例如 <c>account:</c> 是其他帳號、<c>in:</c> 只對到其他帳號的資料夾）。
    /// 這樣的帳號不列入遠端搜尋的狀態。
    /// </summary>
    NotApplicable,
}

/// <summary>一個資料夾要送出的搜尋。</summary>
/// <param name="Folder">資料夾。</param>
/// <param name="Query">搜尋條件；使用標籤的帳號是 <see cref="SearchQuery.GMailRawSearch"/>。</param>
public sealed record RemoteFolderQuery(RemoteSearchFolder Folder, SearchQuery Query)
{
    /// <summary>使用標籤的帳號的 <c>X-GM-RAW</c> 查詢文字；一般的 IMAP 為 <see langword="null"/>。</summary>
    public string? GmailRaw { get; init; }
}

/// <summary>一個帳號的遠端搜尋規劃。</summary>
/// <param name="Outcome">結果。</param>
/// <param name="Folders">要搜尋的資料夾與條件，依搜尋的順序；只有 <see cref="RemoteSearchPlanOutcome.Search"/> 時不是空的。</param>
public sealed record RemoteSearchPlan(RemoteSearchPlanOutcome Outcome, IReadOnlyList<RemoteFolderQuery> Folders)
{
    /// <summary>
    /// 可能有符合的郵件、但化簡後在那裡只剩本機條件而不搜尋的資料夾（例如 Gmail 的垃圾桶中，標籤的條件不可能成立，只剩未讀）；
    /// 結果是 <see cref="RemoteSearchPlanOutcome.LocalConditionsOnly"/> 時就是全部可能有符合郵件的資料夾。
    /// </summary>
    public IReadOnlyList<RemoteSearchFolder> LocalOnlyFolders { get; init; } = [];
}

/// <summary>
/// 把一次搜尋（語法樹與檢視的範圍）規劃成一個帳號的遠端搜尋：搜尋哪些資料夾、各送出什麼條件。純粹的計算，不連網也不讀資料庫。
/// </summary>
/// <remarks>
/// <para>
/// 每個資料夾的條件都是本機查詢（在那個資料夾的郵件上）的超集合：伺服器不支援的子樹以「全部」取代，確定的常數直接化簡，
/// 簡繁通用開啟時文字以「原文 OR 正規化值」比對（見 <see cref="RemoteQueryReducer"/>）。化簡後沒有不在否定之下的文字或欄位條件的資料夾不搜尋。
/// </para>
/// <para>
/// <b>IMAP</b>：頂層 AND 中第一個對到這個帳號的資料夾的 <c>in:</c> 決定搜尋哪些資料夾；沒有時由範圍決定——範圍是檢視集合（星號、所有郵件）時是全部的資料夾，
/// 否則是範圍中的資料夾。垃圾桶與垃圾郵件不搜尋，除非要求也搜尋它們、查詢有不在否定之下指向它們的 <c>in:</c>（這兩種情形另外加入），或範圍就是它們。
/// </para>
/// <para>
/// <b>Gmail</b>：在所有郵件搜尋，範圍是收件匣、標籤或星號時加上對應的運算子；垃圾桶與垃圾郵件的郵件不在所有郵件中，
/// 依同樣的條件在這兩個資料夾另外搜尋（IMAP 的搜尋只涵蓋開啟的信箱）。
/// </para>
/// </remarks>
public sealed class RemoteSearchPlanner
{
    private readonly SearchLocationCatalog _locations;
    private readonly ISearchTextNormalizer _normalizer;
    private readonly DateOnly _today;
    private readonly TimeZoneInfo _zone;

    /// <param name="locations">所有帳號的集合（與本機查詢解析 <c>in:</c> 的是同一份）。</param>
    /// <param name="normalizer">簡繁通用的正規化；關閉時只送原文。</param>
    /// <param name="today">本機時區的今天：<c>today</c>、<c>yesterday</c> 與相對時間以它計算。</param>
    /// <param name="zone">本機時區：日期的界線是它的 0 時。</param>
    public RemoteSearchPlanner(SearchLocationCatalog locations, ISearchTextNormalizer normalizer, DateOnly today, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(normalizer);
        ArgumentNullException.ThrowIfNull(zone);
        _locations = locations;
        _normalizer = normalizer;
        _today = today;
        _zone = zone;
    }

    /// <summary>規劃一個帳號的遠端搜尋。</summary>
    /// <param name="query">有效的語法樹（解析時沒有無效的詞項）。</param>
    /// <param name="account">帳號。</param>
    /// <param name="folders">帳號被同步而且已有同步檢查點的資料夾；沒有檢查點的資料夾還不能寫入副本，所以不搜尋。</param>
    /// <param name="scope">檢視的範圍解析出的集合（可以含有其他帳號的集合）。</param>
    /// <param name="includeTrashAndSpam">要求也搜尋垃圾桶與垃圾郵件。</param>
    public RemoteSearchPlan Plan(SearchNode query, RemoteSearchAccount account, IReadOnlyList<RemoteSearchFolder> folders, IReadOnlyCollection<FolderId> scope, bool includeTrashAndSpam)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(scope);
        HashSet<FolderId> scopeSet = [.. scope];
        List<SearchLocation> scoped = [.. _locations.Locations.Where(location => location.Account == account.Id && scopeSet.Contains(location.Id))];
        if (scoped.Count == 0)
        {
            return new RemoteSearchPlan(RemoteSearchPlanOutcome.NotApplicable, []);
        }

        bool addTrashAndSpam = includeTrashAndSpam || SearchPredicateBuilder.PointsToTrashOrSpam(query, _locations);
        bool keepTrashAndSpam = addTrashAndSpam || scoped.Any(IsTrashOrSpam);
        IEnumerable<RemoteSearchFolder> candidates = account.UsesLabels
            ? GmailFolders(folders, scoped, keepTrashAndSpam, addTrashAndSpam)
            : ImapFolders(query, account, folders, scoped, keepTrashAndSpam, addTrashAndSpam);

        var queries = new List<RemoteFolderQuery>();
        var localOnly = new List<RemoteSearchFolder>();
        foreach (RemoteSearchFolder folder in candidates.Distinct().OrderBy(Rank).ThenBy(folder => folder.Path, StringComparer.Ordinal))
        {
            RemoteNode reduced = new RemoteQueryReducer(account, folder, _locations, _normalizer, _today, _zone).Reduce(query);
            RemoteNode full = account.UsesLabels ? RemoteNode.And([GmailScope(scoped, folder), reduced]) : reduced;
            if (full.IsNone)
            {
                continue;
            }

            if (!RemoteNode.HasPositiveText(reduced))
            {
                localOnly.Add(folder);
                continue;
            }

            if (account.UsesLabels)
            {
                string raw = GmailRawQuery.Build(full);
                queries.Add(new RemoteFolderQuery(folder, SearchQuery.GMailRawSearch(raw)) { GmailRaw = raw });
            }
            else
            {
                queries.Add(new RemoteFolderQuery(folder, ImapRemoteQuery.Build(full)));
            }
        }

        RemoteSearchPlanOutcome outcome = queries.Count > 0
            ? RemoteSearchPlanOutcome.Search
            : localOnly.Count > 0 ? RemoteSearchPlanOutcome.LocalConditionsOnly : RemoteSearchPlanOutcome.NotApplicable;
        return new RemoteSearchPlan(outcome, queries) { LocalOnlyFolders = localOnly };
    }

    private static bool IsTrashOrSpam(SearchLocation location) =>
        location.Kind == SearchLocationKind.Folder && location.Role is SearchLocationRole.Trash or SearchLocationRole.Spam;

    private static bool IsTrashOrSpam(RemoteSearchFolder folder) => folder.Role is CollectionRole.Trash or CollectionRole.Junk;

    /// <summary>搜尋的順序：收件匣、寄件備份、草稿、封存（與 Gmail 的所有郵件）、一般的資料夾、垃圾郵件、垃圾桶。</summary>
    private static int Rank(RemoteSearchFolder folder) => folder.Role switch
    {
        CollectionRole.Inbox => 0,
        CollectionRole.Sent => 1,
        CollectionRole.Drafts => 2,
        CollectionRole.Archive or CollectionRole.All => 3,
        CollectionRole.General => 4,
        CollectionRole.Junk => 5,
        _ => 6,
    };

    private IEnumerable<RemoteSearchFolder> ImapFolders(
        SearchNode query,
        RemoteSearchAccount account,
        IReadOnlyList<RemoteSearchFolder> folders,
        List<SearchLocation> scoped,
        bool keepTrashAndSpam,
        bool addTrashAndSpam)
    {
        // 頂層 AND 中的 in:：郵件一定有副本在它對到的資料夾之一，只搜尋那些資料夾就是超集合
        IReadOnlyList<SearchNode> topLevel = query is SearchAnd and ? and.Operands : [query];
        foreach (SearchTerm term in topLevel.OfType<SearchTerm>().Where(term => term.Field == SearchField.Location))
        {
            HashSet<FolderId> named =
            [
                .. _locations.Resolve(term.Value)
                    .Where(location => location.Account == account.Id && location.Kind == SearchLocationKind.Folder)
                    .Select(location => location.Id),
            ];
            if (named.Count > 0)
            {
                return folders.Where(folder => named.Contains(folder.Id));
            }
        }

        bool everything = scoped.Any(location => location.Kind != SearchLocationKind.Folder);
        IEnumerable<RemoteSearchFolder> chosen = everything ? folders : folders.Where(folder => scoped.Any(location => location.Id == folder.Id));
        if (!keepTrashAndSpam)
        {
            chosen = chosen.Where(folder => !IsTrashOrSpam(folder));
        }

        return addTrashAndSpam ? chosen.Concat(folders.Where(IsTrashOrSpam)) : chosen;
    }

    private static List<RemoteSearchFolder> GmailFolders(
        IReadOnlyList<RemoteSearchFolder> folders,
        List<SearchLocation> scoped,
        bool keepTrashAndSpam,
        bool addTrashAndSpam)
    {
        var chosen = new List<RemoteSearchFolder>();
        if (scoped.Any(location => !IsTrashOrSpam(location)))
        {
            chosen.AddRange(folders.Where(folder => folder.Role == CollectionRole.All));
        }

        if (keepTrashAndSpam)
        {
            chosen.AddRange(folders.Where(folder => IsTrashOrSpam(folder) && scoped.Any(location => location.Id == folder.Id)));
        }

        if (addTrashAndSpam)
        {
            chosen.AddRange(folders.Where(IsTrashOrSpam));
        }

        return chosen;
    }

    /// <summary>
    /// Gmail 的範圍條件：在所有郵件中，範圍的每個集合對應的運算子的 OR（範圍有所有郵件或所有郵件檢視時不加限制）；
    /// 在垃圾桶與垃圾郵件中不加限制（只有要求或範圍就是它們時才搜尋那裡）。
    /// </summary>
    private static RemoteNode GmailScope(List<SearchLocation> scoped, RemoteSearchFolder folder) =>
        folder.Role == CollectionRole.All
            ? RemoteNode.Or(scoped.Select(location => RemoteQueryReducer.GmailLocation(location, folder, positive: true)))
            : RemoteNode.All;
}
