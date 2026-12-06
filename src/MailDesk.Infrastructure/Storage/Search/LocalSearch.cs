using System.Globalization;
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
/// <param name="Coverage">涵蓋範圍；沒有要求、查詢無效或沒有完成時為 <see langword="null"/>。</param>
internal sealed record LocalSearchRead(SearchParseResult? Parse, SearchResultState State, List<ThreadSummary> Items, bool HasMore, SearchCoverage? Coverage)
{
    /// <summary>超過時間預算而被中斷的讀取。</summary>
    public static readonly LocalSearchRead TimedOut = new(null, SearchResultState.Incomplete, [], false, null);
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
/// </remarks>
internal sealed class LocalSearch
{
    private const string ExistingSql = "FROM message m WHERE m.orphaned_at IS NULL AND m.is_superseded = 0";

    private const string VisibleSql = " AND m.is_visible = 1";

    private const string InScopeSql =
        " AND m.thread_id IN (SELECT thread_id FROM thread_folder WHERE folder_id IN (SELECT value FROM json_each(@scope))" + ThreadListReader.FilterSql + ")";

    private readonly ISearchTextNormalizer _normalizer;
    private readonly ISearchIndexStatus? _indexStatus;
    private readonly TimeProvider _time;
    private readonly CultureInfo _culture;

    /// <param name="normalizer">簡繁通用的正規化。</param>
    /// <param name="indexStatus">全文索引補上的進度；沒有時涵蓋範圍的進度是 <c>default</c>。</param>
    /// <param name="time">現在時間與本機時區：日期的界線是本機的 0 時。</param>
    /// <param name="culture">介面語言：決定 <c>in:</c> 接受的角色名稱。</param>
    public LocalSearch(ISearchTextNormalizer normalizer, ISearchIndexStatus? indexStatus, TimeProvider time, CultureInfo culture)
    {
        _normalizer = normalizer;
        _indexStatus = indexStatus;
        _time = time;
        _culture = culture;
    }

    /// <summary>
    /// 在呼叫端的讀取交易中讀取排在 <paramref name="after"/> 之後的最多 <paramref name="count"/> 個討論串；
    /// <paramref name="withCoverage"/> 時另外計算涵蓋範圍。<paramref name="interrupt"/> 取消時中斷正在執行的敘述並擲出
    /// <see cref="OperationCanceledException"/>。
    /// </summary>
    public LocalSearchRead ReadPage(
        SqliteConnection connection,
        SqliteTransaction transaction,
        MailboxView view,
        ThreadSortKey after,
        int count,
        bool withCoverage,
        CancellationToken interrupt) =>
        SqliteInterrupt.Run(connection, () => Read(connection, transaction, view, after, count, boundary: null, withCoverage, interrupt), interrupt);

    /// <summary>
    /// 在呼叫端的讀取交易中讀取排在 <paramref name="boundary"/> 之前與正在界線上的所有討論串，以及界線之後是否還有討論串；
    /// <paramref name="withCoverage"/> 時另外計算涵蓋範圍。<paramref name="interrupt"/> 取消時中斷正在執行的敘述並擲出
    /// <see cref="OperationCanceledException"/>。
    /// </summary>
    public LocalSearchRead ReadRange(
        SqliteConnection connection,
        SqliteTransaction transaction,
        MailboxView view,
        ThreadSortKey boundary,
        bool withCoverage,
        CancellationToken interrupt) =>
        SqliteInterrupt.Run(connection, () => Read(connection, transaction, view, ThreadSortKey.Top, 0, boundary, withCoverage, interrupt), interrupt);

    private LocalSearchRead Read(
        SqliteConnection connection,
        SqliteTransaction transaction,
        MailboxView view,
        ThreadSortKey after,
        int count,
        ThreadSortKey? boundary,
        bool withCoverage,
        CancellationToken interrupt)
    {
        SearchCatalog catalog = SearchCatalogReader.Read(connection, transaction, _culture);
        SearchParseResult parse = SearchQueryParser.Parse(view.SearchText, catalog.Locations);
        if (!parse.IsValid)
        {
            return new LocalSearchRead(parse, SearchResultState.Invalid, [], false, null);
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
        var builder = new SearchPredicateBuilder(catalog, _normalizer, today, zone, pending, structuredOnly: false);

        // 沒有任何實際的條件（只有沒有可搜尋內容的文字）或一定不符合時沒有結果；一定符合時是範圍內的所有討論串
        SearchPredicate predicate = (query is null ? null : builder.Build(query)) ?? SearchPredicate.False;
        List<Hit> hits = [];
        bool hasMore = false;
        if (!predicate.IsConstant || predicate.Value)
        {
            interrupt.ThrowIfCancellationRequested();
            (hits, hasMore) = Hits(connection, transaction, candidates, predicate.Sql ?? "1", builder.Parameters, after, count, boundary);
        }

        interrupt.ThrowIfCancellationRequested();
        List<ThreadSummary> items = Summaries(connection, transaction, scope, hits);
        SearchCoverage? coverage = null;
        if (withCoverage)
        {
            interrupt.ThrowIfCancellationRequested();
            coverage = Coverage(connection, transaction, catalog, query, candidates, today, zone, pending);
        }

        return new LocalSearchRead(parse, SearchResultState.Completed, items, hasMore, coverage);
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
    /// 符合的討論串與它最新一封符合的郵件，依清單順序。有 <paramref name="boundary"/> 時讀到界線以內的全部（再多讀一列判斷之後是否還有），
    /// 否則讀排在 <paramref name="after"/> 之後的 <paramref name="count"/> 個。
    /// </summary>
    private static (List<Hit> Hits, bool HasMore) Hits(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Candidates candidates,
        string predicate,
        Dictionary<string, object> parameters,
        ThreadSortKey after,
        int count,
        ThreadSortKey? boundary)
    {
        string sql =
            "WITH hits(thread, at, id) AS (SELECT m.thread_id, m.received_at, m.id " + candidates.Sql + " AND " + predicate + "),"
            + " latest(thread, at, id) AS (SELECT thread, at, id FROM"
            + " (SELECT thread, at, id, row_number() OVER (PARTITION BY thread ORDER BY at DESC, id DESC) AS n FROM hits) WHERE n = 1)"
            + " SELECT thread, at, id FROM latest"
            + (boundary is null ? " WHERE (at, thread) < (@last, @thread)" : string.Empty)
            + " ORDER BY at DESC, thread DESC"
            + (boundary is null ? " LIMIT @limit" : string.Empty);

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // SQL 由這個類別與條件建立器中的常數片段組成，值一律以參數傳遞
        command.CommandText = sql;
#pragma warning restore CA2100
        candidates.Bind(command);
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        if (boundary is null)
        {
            command.Parameters.AddWithValue("@last", after.LastMessageAt);
            command.Parameters.AddWithValue("@thread", after.Thread);
            command.Parameters.AddWithValue("@limit", (long)count + 1);
        }

        var hits = new List<Hit>();
        bool hasMore = false;
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            var hit = new Hit(new ThreadSortKey(reader.GetInt64(1), reader.GetInt64(0)), reader.GetInt64(2));
            bool beyond = boundary is { } key ? ThreadSortKey.InListOrder(hit.Key, key) > 0 : hits.Count >= count;
            if (beyond)
            {
                hasMore = true;
                break;
            }

            hits.Add(hit);
        }

        return (hits, hasMore);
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
    /// 涵蓋範圍：以範圍與結構化條件（文字與欄位詞項視為不加限制）計算參與的郵件數與其中內文已索引的郵件數、
    /// 範圍內回補尚未完成（或還沒有開始同步）的帳號，以及全文索引補上的進度。
    /// </summary>
    private SearchCoverage Coverage(
        SqliteConnection connection,
        SqliteTransaction transaction,
        SearchCatalog catalog,
        SearchNode? query,
        Candidates candidates,
        DateOnly today,
        TimeZoneInfo zone,
        PendingMemberships pending)
    {
        var builder = new SearchPredicateBuilder(catalog, _normalizer, today, zone, pending, structuredOnly: true);
        SearchPredicate structured = (query is null ? null : builder.Build(query)) ?? SearchPredicate.True;
        int messages = 0;
        int indexed = 0;
        if (!structured.IsConstant || structured.Value)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
#pragma warning disable CA2100 // SQL 由這個類別與條件建立器中的常數片段組成，值一律以參數傳遞
            command.CommandText =
                "SELECT count(*), coalesce(sum(EXISTS (SELECT 1 FROM search_document d WHERE d.message_id = m.id AND d.body_indexed = 1)), 0) "
                + candidates.Sql + (structured.IsConstant ? string.Empty : " AND " + structured.Sql);
#pragma warning restore CA2100
            candidates.Bind(command);
            foreach ((string name, object value) in builder.Parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            using SqliteDataReader reader = command.ExecuteReader();
            reader.Read();
            messages = (int)reader.GetInt64(0);
            indexed = (int)reader.GetInt64(1);
        }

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
            command.Parameters.AddWithValue("@scope", candidates.Scope);
            incomplete = Read(command, r => new AccountId(r.GetInt64(0)));
        }

        return new SearchCoverage(messages, indexed, incomplete, _indexStatus?.Current ?? default);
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

    /// <summary>參與搜尋的郵件：存在、不是被取代的草稿伺服器副本、討論串在範圍中（套用篩選），必要時排除不可見的郵件。</summary>
    private sealed record Candidates(string Scope, ThreadFilter Filter, bool ExcludeTrashAndSpam)
    {
        public string Sql => ExistingSql + (ExcludeTrashAndSpam ? VisibleSql : string.Empty) + InScopeSql;

        public void Bind(SqliteCommand command)
        {
            command.Parameters.AddWithValue("@scope", Scope);
            command.Parameters.AddWithValue("@unread", Filter == ThreadFilter.Unread ? 1L : 0L);
            command.Parameters.AddWithValue("@starred", Filter == ThreadFilter.Starred ? 1L : 0L);
            command.Parameters.AddWithValue("@attachments", Filter == ThreadFilter.HasAttachments ? 1L : 0L);
        }
    }
}
