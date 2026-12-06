using System.Globalization;
using System.Text;
using MailDesk.Core.Mail;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>搜尋的一次讀取的結果。</summary>
/// <param name="Parse">這次讀取時的解析結果。</param>
/// <param name="State">完成、查詢無效或沒有完成（超過時間預算）。</param>
/// <param name="Items">依清單順序的討論串。</param>
/// <param name="HasMore">讀到的範圍之後還有討論串。</param>
/// <param name="Coverage">
/// 涵蓋範圍；沒有要求、查詢無效、沒有完成，或計數不在快取中（<see cref="CoverageMissing"/>）時為 <see langword="null"/>。
/// </param>
internal sealed record LocalSearchRead(SearchParseResult? Parse, SearchResultState State, List<ThreadSummary> Items, bool HasMore, SearchCoverage? Coverage)
{
    /// <summary>超過時間預算而被中斷的讀取。</summary>
    public static readonly LocalSearchRead TimedOut = new(null, SearchResultState.Incomplete, [], false, null);

    /// <summary>要求了涵蓋範圍、查詢已經執行，但計數不在快取中：要另外以 <see cref="LocalSearch.ReadCoverage"/> 計算。</summary>
    public bool CoverageMissing { get; init; }
}

/// <summary>
/// 本機搜尋：在呼叫端的讀取交易中解析搜尋文字、規劃並執行，結果是範圍內至少有一封符合的郵件的討論串。
/// </summary>
/// <remarks>
/// <para>
/// 只有存在的郵件參與：有副本（不是孤兒）、不是被取代的草稿伺服器副本；索引中的孤兒列與已不存在的識別碼因為與郵件表聯結而被排除。
/// 範圍是「討論串在範圍的集合中有成員關係」，清單的篩選套用在那些成員關係列上；<c>in:</c> 與 <c>account:</c> 是郵件的條件，
/// 所以與範圍取交集。範圍不是垃圾桶或垃圾郵件、查詢也沒有不在否定之下指向它們的 <c>in:</c>、而且沒有要求也搜尋它們時，
/// 只在垃圾桶或垃圾郵件有副本的郵件（不可見的郵件）不參與；要求也搜尋它們時，範圍另外加上帳號範圍內的垃圾桶與垃圾郵件。
/// </para>
/// <para>
/// 結果依「討論串中符合的郵件的最大收信時間」由新到舊、相同時討論串識別碼由大到小，以這個鍵做鍵集分頁；
/// 每個結果的最後時間就是這個鍵，摘要是最新一封符合的郵件的摘要（還沒有摘要時沒有），未讀是範圍的成員關係中有未讀。
/// 查詢的條件只剩下沒有可搜尋內容的文字（例如只有標點）時沒有結果。
/// </para>
/// <para>
/// 符合的郵件依識別碼由大到小分段讀取，湊滿需要的討論串就停止，常見的詞不必讀完全部命中再排序（見 <see cref="Hits"/>）。
/// 涵蓋範圍的計數要讀範圍內所有的郵件，所以不在讀取結果的同時計算：結果的讀取只從快取取得計數，
/// 不在快取中時由呼叫端另外以 <see cref="ReadCoverage"/> 計算。
/// </para>
/// </remarks>
internal sealed class LocalSearch
{
    // 第一段涵蓋最新的郵件那一秒往前一天；之後每段的秒數加倍。常見的詞在前一兩段就湊滿一頁，
    // 罕見的詞或沒有符合的查詢約十幾段就讀完全部，每段只讀那一段的索引命中
    private const long FirstWindowSeconds = 86_400;

    private const string ExistingSql = "FROM message m WHERE m.orphaned_at IS NULL AND m.is_superseded = 0";

    private const string VisibleSql = " AND m.is_visible = 1";

    // 計數讀範圍內所有的郵件：討論串的集合取出一次，再依討論串找郵件
    private const string InScopeSql =
        " AND m.thread_id IN (SELECT thread_id FROM thread_folder WHERE folder_id IN (SELECT value FROM json_each(@scope))" + ThreadListReader.FilterSql + ")";

    // 分段讀取只檢查每段中符合的郵件：逐封以成員關係的主鍵確認，不必每段都取出範圍內所有的討論串；
    // 這個寫法也讓分段的識別碼範圍（而不是討論串的索引）成為讀取郵件的方式
    private const string InScopeEachSql =
        " AND EXISTS (SELECT 1 FROM thread_folder WHERE thread_id = m.thread_id AND folder_id IN (SELECT value FROM json_each(@scope))" + ThreadListReader.FilterSql + ")";

    private readonly ISearchTextNormalizer _normalizer;
    private readonly ISearchIndexStatus? _indexStatus;
    private readonly SearchCoverageCache _coverage;
    private readonly TimeProvider _time;
    private readonly CultureInfo _culture;

    /// <param name="normalizer">簡繁通用的正規化。</param>
    /// <param name="indexStatus">全文索引補上的進度；沒有時涵蓋範圍的進度是 <c>default</c>。</param>
    /// <param name="coverage">涵蓋範圍的計數的快取。</param>
    /// <param name="time">現在時間與本機時區：日期的界線是本機的 0 時。</param>
    /// <param name="culture">介面語言：決定 <c>in:</c> 接受的角色名稱。</param>
    public LocalSearch(ISearchTextNormalizer normalizer, ISearchIndexStatus? indexStatus, SearchCoverageCache coverage, TimeProvider time, CultureInfo culture)
    {
        _normalizer = normalizer;
        _indexStatus = indexStatus;
        _coverage = coverage;
        _time = time;
        _culture = culture;
    }

    /// <summary>
    /// 在呼叫端的讀取交易中讀取排在 <paramref name="after"/> 之後的最多 <paramref name="count"/> 個討論串。
    /// <paramref name="coverageVersion"/> 不是 <see langword="null"/> 時另外附上涵蓋範圍，但只在計數已在快取中時；
    /// 它是開始讀取之前取得的 <see cref="SearchCoverageCache.Version"/>。
    /// <paramref name="interrupt"/> 取消時中斷正在執行的敘述並擲出 <see cref="OperationCanceledException"/>。
    /// </summary>
    public LocalSearchRead ReadPage(
        SqliteConnection connection,
        SqliteTransaction transaction,
        MailboxView view,
        ThreadSortKey after,
        int count,
        long? coverageVersion,
        CancellationToken interrupt) =>
        SqliteInterrupt.Run(connection, () => Read(connection, transaction, view, after, count, boundary: null, coverageVersion, interrupt), interrupt);

    /// <summary>
    /// 在呼叫端的讀取交易中讀取排在 <paramref name="boundary"/> 之前與正在界線上的所有討論串，以及界線之後是否還有討論串；
    /// 涵蓋範圍與取消同 <see cref="ReadPage"/>。
    /// </summary>
    public LocalSearchRead ReadRange(
        SqliteConnection connection,
        SqliteTransaction transaction,
        MailboxView view,
        ThreadSortKey boundary,
        long? coverageVersion,
        CancellationToken interrupt) =>
        SqliteInterrupt.Run(connection, () => Read(connection, transaction, view, ThreadSortKey.Top, 0, boundary, coverageVersion, interrupt), interrupt);

    /// <summary>
    /// 在呼叫端的讀取交易中計算涵蓋範圍：以範圍與結構化條件（文字與欄位詞項視為不加限制）計算參與的郵件數與其中內文已索引的郵件數、
    /// 範圍內回補尚未完成（或還沒有開始同步）的帳號，以及全文索引補上的進度。計數在快取中時直接使用，否則計算後存入快取。
    /// </summary>
    /// <param name="connection">讀取連線。</param>
    /// <param name="transaction">讀取交易。</param>
    /// <param name="view">搜尋的檢視。</param>
    /// <param name="version">開始讀取之前取得的 <see cref="SearchCoverageCache.Version"/>。</param>
    /// <param name="interrupt">取消時中斷正在執行的敘述並擲出 <see cref="OperationCanceledException"/>。</param>
    /// <returns>涵蓋範圍；查詢無效時為 <see langword="null"/>。</returns>
    public SearchCoverage? ReadCoverage(SqliteConnection connection, SqliteTransaction transaction, MailboxView view, long version, CancellationToken interrupt) =>
        SqliteInterrupt.Run(
            connection,
            () =>
            {
                if (Plan(connection, transaction, view, out _) is not { } plan)
                {
                    return null;
                }

                CoverageQuery query = CoverageQueryOf(plan);
                if (!_coverage.TryGet(query.Key, version, out SearchCoverageCounts counts))
                {
                    counts = Count(connection, transaction, plan.Candidates, query);
                    _coverage.Store(query.Key, version, counts);
                }

                interrupt.ThrowIfCancellationRequested();
                return Coverage(connection, transaction, plan, counts);
            },
            interrupt);

    private LocalSearchRead Read(
        SqliteConnection connection,
        SqliteTransaction transaction,
        MailboxView view,
        ThreadSortKey after,
        int count,
        ThreadSortKey? boundary,
        long? coverageVersion,
        CancellationToken interrupt)
    {
        if (Plan(connection, transaction, view, out SearchParseResult parse) is not { } plan)
        {
            return new LocalSearchRead(parse, SearchResultState.Invalid, [], false, null);
        }

        var builder = new SearchPredicateBuilder(plan.Catalog, _normalizer, plan.Today, plan.Zone, plan.Pending, structuredOnly: false) { Windowed = true };

        // 沒有任何實際的條件（只有沒有可搜尋內容的文字）或一定不符合時沒有結果；一定符合時是範圍內的所有討論串
        SearchPredicate predicate = (plan.Query is null ? null : builder.Build(plan.Query)) ?? SearchPredicate.False;
        List<Hit> hits = [];
        bool hasMore = false;
        if (!predicate.IsConstant || predicate.Value)
        {
            interrupt.ThrowIfCancellationRequested();
            (hits, hasMore) = Hits(connection, transaction, plan.Candidates, predicate.Sql ?? "1", builder.Parameters, after, count, boundary, interrupt);
        }

        interrupt.ThrowIfCancellationRequested();
        List<ThreadSummary> items = Summaries(connection, transaction, plan.Scope, hits);
        SearchCoverage? coverage = null;
        if (coverageVersion is { } version && _coverage.TryGet(CoverageQueryOf(plan).Key, version, out SearchCoverageCounts counts))
        {
            interrupt.ThrowIfCancellationRequested();
            coverage = Coverage(connection, transaction, plan, counts);
        }

        return new LocalSearchRead(parse, SearchResultState.Completed, items, hasMore, coverage) { CoverageMissing = coverageVersion is not null && coverage is null };
    }

    /// <summary>解析搜尋文字並決定範圍、參與的郵件、日期與未結束操作的成員關係；查詢無效時傳回 <see langword="null"/>。</summary>
    private SearchPlan? Plan(SqliteConnection connection, SqliteTransaction transaction, MailboxView view, out SearchParseResult parse)
    {
        SearchCatalog catalog = SearchCatalogReader.Read(connection, transaction, _culture);
        parse = SearchQueryParser.Parse(view.SearchText, catalog.Locations);
        if (!parse.IsValid)
        {
            return null;
        }

        SearchNode? query = parse.Query;
        HashSet<long> scope = ThreadListReader.ResolveCollections(connection, transaction, view);
        if (view.SearchIncludesTrashAndSpam)
        {
            scope.UnionWith(TrashAndSpam(connection, transaction, view.Account));
        }

        bool excludeTrashAndSpam = !view.SearchIncludesTrashAndSpam
            && !catalog.Locations.Locations.Any(l => scope.Contains(l.Id.Value) && l.Role is SearchLocationRole.Trash or SearchLocationRole.Spam)
            && !(query is not null && SearchPredicateBuilder.PointsToTrashOrSpam(query, catalog.Locations));
        var candidates = new Candidates(MailSql.JsonArray(scope), view.Filter, excludeTrashAndSpam);

        DateTimeOffset now = _time.GetUtcNow();
        TimeZoneInfo zone = _time.LocalTimeZone;
        DateOnly today = SearchValues.Today(now, zone);
        PendingMemberships pending = query is not null && SearchPredicateBuilder.HasLocation(query) ? Pending(connection, transaction) : PendingMemberships.None;
        return new SearchPlan(catalog, query, scope, candidates, today, zone, pending);
    }

    /// <summary>帳號範圍內的垃圾桶與垃圾郵件。</summary>
    private static List<long> TrashAndSpam(SqliteConnection connection, SqliteTransaction transaction, AccountId? account)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT id FROM folder WHERE role IN ('{MailSql.TrashRole}', '{MailSql.JunkRole}') AND (@account IS NULL OR account_id = @account)";
        command.Parameters.AddWithValue("@account", account is { } a ? a.Value : DBNull.Value);
        return Read(command, r => r.GetInt64(0));
    }

    /// <summary>
    /// 有未結束操作的郵件投影後所在的資料夾與標籤（標籤只在有副本在所有郵件資料夾時算）。
    /// 未結束的操作通常很少，所以只在查詢有 <c>in:</c> 時計算，而且只投影它們所在的討論串。
    /// </summary>
    private static PendingMemberships Pending(SqliteConnection connection, SqliteTransaction transaction)
    {
        List<(long Message, long Thread)> targets;
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText =
                "SELECT DISTINCT t.message_id, m.thread_id FROM operation_target t JOIN operation o ON o.id = t.operation_id JOIN message m ON m.id = t.message_id"
                + " WHERE o.state IN " + OperationSql.Unfinished;
            targets = Read(command, r => (r.GetInt64(0), r.GetInt64(1)));
        }

        if (targets.Count == 0)
        {
            return PendingMemberships.None;
        }

        Dictionary<long, ProjectedMessage> projected = OperationProjectionReader.ForThreads(
            connection,
            transaction,
            ("@ids", MailSql.JsonArray(targets.Select(t => t.Thread).Distinct())));
        var pairs = new List<string>();
        foreach (long message in targets.Select(t => t.Message).Distinct())
        {
            if (!projected.TryGetValue(message, out ProjectedMessage? state))
            {
                continue;
            }

            HashSet<long> collections = [.. state.Copies.Select(c => c.Folder)];
            if (state.Copies.Any(c => c.Role == MailSql.AllRole))
            {
                collections.UnionWith(state.Labels);
            }

            pairs.AddRange(collections.Select(c => string.Create(CultureInfo.InvariantCulture, $"[{message},{c}]")));
        }

        return new PendingMemberships(MailSql.JsonArray(targets.Select(t => t.Message).Distinct()), "[" + string.Join(',', pairs) + "]");
    }

    /// <summary>
    /// 符合的討論串與它最新一封符合的郵件，依清單順序。有 <paramref name="boundary"/> 時讀到界線以內的全部（再多讀一個判斷之後是否還有），
    /// 否則讀排在 <paramref name="after"/> 之後的 <paramref name="count"/> 個。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 郵件識別碼由收信時間的秒產生（同一秒內再加序號，序號用盡時才用下一秒），所以識別碼小於某一秒第一個識別碼的郵件，
    /// 收信時間一定早於那一秒。唯一的例外是本機草稿郵件：保存時收信時間改為保存的時間，識別碼不變。
    /// 因此先讀收信時間晚於識別碼那一秒的本機草稿郵件，再從最大的識別碼開始依識別碼由大到小分段讀取符合的郵件
    /// （每段從某一秒的第一個識別碼開始，涵蓋的秒數逐段加倍），累積每個討論串最新一封符合的郵件。
    /// </para>
    /// <para>
    /// 讀完一段之後，還沒讀到的郵件收信時間都早於這段開始的那一秒；最新符合時間不早於那一秒的討論串，鍵已經確定，
    /// 而且排在所有其他討論串之前。這些討論串已經足夠回答時停止，所以結果與讀完全部命中再排序相同。
    /// 每段的條件中全文索引的子查詢只取那一段的 rowid，常見的詞因此只讀最新的一小部分命中。
    /// </para>
    /// </remarks>
    private static (List<Hit> Hits, bool HasMore) Hits(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Candidates candidates,
        string predicate,
        Dictionary<string, object> parameters,
        ThreadSortKey after,
        int count,
        ThreadSortKey? boundary,
        CancellationToken interrupt)
    {
        long? top;
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT max(id) FROM message";
            top = command.ExecuteScalar() as long?;
        }

        if (top is not { } highest)
        {
            return ([], false);
        }

        using SqliteCommand window = connection.CreateCommand();
        window.Transaction = transaction;
#pragma warning disable CA2100 // SQL 由這個類別與條件建立器中的常數片段組成，值一律以參數傳遞
        window.CommandText =
            "SELECT m.thread_id, m.received_at, m.id " + candidates.EachSql
            + $" AND m.id BETWEEN {SearchPredicateBuilder.WindowLow} AND {SearchPredicateBuilder.WindowHigh} AND " + predicate;
#pragma warning restore CA2100
        candidates.Bind(window);
        foreach ((string name, object value) in parameters)
        {
            window.Parameters.AddWithValue(name, value);
        }

        SqliteParameter low = window.Parameters.Add(SearchPredicateBuilder.WindowLow, SqliteType.Integer);
        SqliteParameter high = window.Parameters.Add(SearchPredicateBuilder.WindowHigh, SqliteType.Integer);
        var latest = new Dictionary<long, Hit>();
        foreach (long draft in LateDrafts(connection, transaction))
        {
            ReadWindow(window, low, high, draft, draft, latest);
        }

        long second = MessageIdLayout.SecondOfId(highest);
        long span = FirstWindowSeconds;
        long last = highest;
        while (true)
        {
            interrupt.ThrowIfCancellationRequested();
            long first = Math.Max(0, second - span + 1);
            ReadWindow(window, low, high, MessageIdLayout.FirstIdOf(first), last, latest);
            if (Settle(latest, first == 0 ? null : first * 1000, after, count, boundary) is { } done)
            {
                return done;
            }

            last = MessageIdLayout.FirstIdOf(first) - 1;
            second = first - 1;
            span = Math.Min(span * 2, MessageIdLayout.MaxSecond + 1);
        }
    }

    /// <summary>
    /// 收信時間晚於識別碼那一秒的本機草稿郵件（識別鍵以本機草稿的前置字串開頭）；它們不多，各自單獨讀取。
    /// </summary>
    private static List<long> LateDrafts(SqliteConnection connection, SqliteTransaction transaction)
    {
        string prefix = MailStore.LocalDraftKeyPrefix;
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        // CROSS JOIN 固定以帳號為外層，郵件以識別鍵的索引（帳號、識別鍵的範圍）找，不掃描整個郵件表
        command.CommandText =
            "SELECT m.id FROM account a CROSS JOIN message m ON m.account_id = a.id"
            + " WHERE m.identity_key >= @prefix AND m.identity_key < @beyond"
            + $" AND m.received_at >= ((m.id >> {MessageIdLayout.SequenceBits}) + 1) * 1000";
        command.Parameters.AddWithValue("@prefix", prefix);
        command.Parameters.AddWithValue("@beyond", string.Concat(prefix.AsSpan(0, prefix.Length - 1), ((char)(prefix[^1] + 1)).ToString()));
        return Read(command, r => r.GetInt64(0));
    }

    /// <summary>讀取識別碼在 <paramref name="from"/> 到 <paramref name="to"/>（都含）之間的符合郵件，記下每個討論串最新一封。</summary>
    private static void ReadWindow(SqliteCommand command, SqliteParameter low, SqliteParameter high, long from, long to, Dictionary<long, Hit> latest)
    {
        low.Value = from;
        high.Value = to;
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            var hit = new Hit(new ThreadSortKey(reader.GetInt64(1), reader.GetInt64(0)), reader.GetInt64(2));
            if (!latest.TryGetValue(hit.Key.Thread, out Hit current) || IsNewer(hit, current))
            {
                latest[hit.Key.Thread] = hit;
            }
        }
    }

    /// <summary>同一個討論串中較新的符合郵件：收信時間較晚，相同時識別碼較大。</summary>
    private static bool IsNewer(Hit x, Hit y) =>
        x.Key.LastMessageAt != y.Key.LastMessageAt ? x.Key.LastMessageAt > y.Key.LastMessageAt : x.Message > y.Message;

    /// <summary>
    /// 讀完一段之後，已經能回答時傳回結果。<paramref name="bound"/> 是還沒讀到的郵件收信時間的上限（不含）；
    /// <see langword="null"/> 表示全部讀完。
    /// </summary>
    private static (List<Hit> Hits, bool HasMore)? Settle(Dictionary<long, Hit> latest, long? bound, ThreadSortKey after, int count, ThreadSortKey? boundary)
    {
        List<Hit> settled = [.. latest.Values.Where(h => (bound is not { } b || h.Key.LastMessageAt >= b) && ThreadSortKey.InListOrder(h.Key, after) > 0)];
        bool answered = bound is null
            || (boundary is { } edge ? settled.Exists(h => ThreadSortKey.InListOrder(h.Key, edge) > 0) : settled.Count > count);
        if (!answered)
        {
            return null;
        }

        settled.Sort(static (x, y) => ThreadSortKey.InListOrder(x.Key, y.Key));
        int take = Math.Min(count, settled.Count);
        if (boundary is { } limit)
        {
            int beyond = settled.FindIndex(h => ThreadSortKey.InListOrder(h.Key, limit) > 0);
            take = beyond < 0 ? settled.Count : beyond;
        }

        return (settled[..take], settled.Count > take);
    }

    /// <summary>清單項目：討論串的彙總，最後時間是符合的郵件的最大收信時間，摘要取最新一封符合的郵件，未讀依範圍的成員關係。</summary>
    private static List<ThreadSummary> Summaries(SqliteConnection connection, SqliteTransaction transaction, HashSet<long> scope, List<Hit> hits)
    {
        if (hits.Count == 0)
        {
            return [];
        }

        var unread = new Dictionary<long, long>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText =
                "SELECT thread_id, max(unread_count) FROM thread_folder"
                + " WHERE folder_id IN (SELECT value FROM json_each(@scope)) AND thread_id IN (SELECT value FROM json_each(@threads)) GROUP BY thread_id";
            command.Parameters.AddWithValue("@scope", MailSql.JsonArray(scope));
            command.Parameters.AddWithValue("@threads", MailSql.JsonArray(hits.Select(h => h.Key.Thread)));
            foreach ((long thread, long count) in Read(command, r => (r.GetInt64(0), r.GetInt64(1))))
            {
                unread[thread] = count;
            }
        }

        var snippets = new Dictionary<long, string?>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT id, snippet FROM message WHERE id IN (SELECT value FROM json_each(@ids))";
            command.Parameters.AddWithValue("@ids", MailSql.JsonArray(hits.Select(h => h.Message)));
            Dictionary<long, string?> byMessage = Read(command, r => (Id: r.GetInt64(0), Snippet: r.StringOrNull(1))).ToDictionary(r => r.Id, r => r.Snippet);
            foreach (Hit hit in hits)
            {
                snippets[hit.Key.Thread] = byMessage.GetValueOrDefault(hit.Message);
            }
        }

        List<ThreadListReader.Membership> rows = [.. hits.Select(h => new ThreadListReader.Membership(h.Key, unread.GetValueOrDefault(h.Key.Thread)))];
        return ThreadListReader.Summaries(connection, transaction, rows, snippets);
    }

    /// <summary>
    /// 涵蓋範圍的結構化條件（文字與欄位詞項視為不加限制）與它的快取鍵：鍵涵蓋參與的郵件、範圍、篩選、條件與條件的參數。
    /// </summary>
    private CoverageQuery CoverageQueryOf(SearchPlan plan)
    {
        var builder = new SearchPredicateBuilder(plan.Catalog, _normalizer, plan.Today, plan.Zone, plan.Pending, structuredOnly: true);
        SearchPredicate structured = (plan.Query is null ? null : builder.Build(plan.Query)) ?? SearchPredicate.True;
        var key = new StringBuilder(plan.Candidates.Sql)
            .Append('|').Append(plan.Candidates.Scope)
            .Append('|').Append(plan.Candidates.Filter)
            .Append('|').Append(structured.Sql ?? (structured.Value ? "true" : "false"));
        foreach ((string name, object value) in builder.Parameters.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            key.Append('|').Append(name).Append('=').Append(Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        return new CoverageQuery(key.ToString(), structured, builder.Parameters);
    }

    /// <summary>範圍與結構化條件下參與的郵件數與其中內文已索引的郵件數。</summary>
    private static SearchCoverageCounts Count(SqliteConnection connection, SqliteTransaction transaction, Candidates candidates, CoverageQuery query)
    {
        SearchPredicate structured = query.Structured;
        if (structured.IsConstant && !structured.Value)
        {
            return default;
        }

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // SQL 由這個類別與條件建立器中的常數片段組成，值一律以參數傳遞
        command.CommandText =
            "SELECT count(*), coalesce(sum(EXISTS (SELECT 1 FROM search_document d WHERE d.message_id = m.id AND d.body_indexed = 1)), 0) "
            + candidates.Sql + (structured.IsConstant ? string.Empty : " AND " + structured.Sql);
#pragma warning restore CA2100
        candidates.Bind(command);
        foreach ((string name, object value) in query.Parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        using SqliteDataReader reader = command.ExecuteReader();
        reader.Read();
        return new SearchCoverageCounts((int)reader.GetInt64(0), (int)reader.GetInt64(1));
    }

    /// <summary>以計數組成涵蓋範圍：另外讀取範圍內回補尚未完成（或還沒有開始同步）的帳號，以及全文索引補上的進度。</summary>
    private SearchCoverage Coverage(SqliteConnection connection, SqliteTransaction transaction, SearchPlan plan, SearchCoverageCounts counts)
    {
        List<AccountId> incomplete;
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText =
                """
                SELECT a.id FROM account a
                WHERE a.id IN (SELECT account_id FROM folder WHERE id IN (SELECT value FROM json_each(@scope)))
                  AND (EXISTS (SELECT 1 FROM folder_sync s JOIN folder f ON f.id = s.folder_id WHERE f.account_id = a.id AND s.synced_min_uid > 1)
                       OR NOT EXISTS (SELECT 1 FROM folder_sync s JOIN folder f ON f.id = s.folder_id WHERE f.account_id = a.id))
                ORDER BY a.id
                """;
            command.Parameters.AddWithValue("@scope", plan.Candidates.Scope);
            incomplete = Read(command, r => new AccountId(r.GetInt64(0)));
        }

        return new SearchCoverage(counts.Messages, counts.IndexedBodies, incomplete, _indexStatus?.Current ?? default);
    }

    private static List<T> Read<T>(SqliteCommand command, Func<SqliteDataReader, T> map)
    {
        var rows = new List<T>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    /// <summary>一個符合的討論串：排序鍵（符合的郵件的最大收信時間、討論串）與最新一封符合的郵件。</summary>
    private readonly record struct Hit(ThreadSortKey Key, long Message);

    /// <summary>一次讀取的規劃：目錄、語法樹、範圍、參與的郵件、日期與未結束操作的成員關係。</summary>
    private sealed record SearchPlan(
        SearchCatalog Catalog,
        SearchNode? Query,
        HashSet<long> Scope,
        Candidates Candidates,
        DateOnly Today,
        TimeZoneInfo Zone,
        PendingMemberships Pending);

    /// <summary>涵蓋範圍的計數的快取鍵、結構化條件與它的參數。</summary>
    private sealed record CoverageQuery(string Key, SearchPredicate Structured, Dictionary<string, object> Parameters);

    /// <summary>參與搜尋的郵件：存在、不是被取代的草稿伺服器副本、討論串在範圍中（套用篩選），必要時排除不可見的郵件。</summary>
    private sealed record Candidates(string Scope, ThreadFilter Filter, bool ExcludeTrashAndSpam)
    {
        /// <summary>讀取範圍內所有參與的郵件（計數）時的條件。</summary>
        public string Sql => ExistingSql + (ExcludeTrashAndSpam ? VisibleSql : string.Empty) + InScopeSql;

        /// <summary>分段讀取符合的郵件時的條件：範圍逐封確認。</summary>
        public string EachSql => ExistingSql + (ExcludeTrashAndSpam ? VisibleSql : string.Empty) + InScopeEachSql;

        public void Bind(SqliteCommand command)
        {
            command.Parameters.AddWithValue("@scope", Scope);
            command.Parameters.AddWithValue("@unread", Filter == ThreadFilter.Unread ? 1L : 0L);
            command.Parameters.AddWithValue("@starred", Filter == ThreadFilter.Starred ? 1L : 0L);
            command.Parameters.AddWithValue("@attachments", Filter == ThreadFilter.HasAttachments ? 1L : 0L);
        }
    }
}
