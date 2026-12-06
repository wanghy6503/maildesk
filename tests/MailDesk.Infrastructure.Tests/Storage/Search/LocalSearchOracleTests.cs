using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.SyntheticMail;
using MailDesk.SyntheticMail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 在合成資料集上以獨立算出的答案對照搜尋結果：答案直接以 SQL 與最小的全文查詢算出符合的郵件，
/// 依「討論串中符合的郵件的最大收信時間」由新到舊、相同時討論串識別碼由大到小排序，摘要取最新一封符合的郵件。
/// 搜尋經由清單來源逐頁讀完（多種頁大小），每一頁接續上一頁的鍵，不重複也不遺漏；之後的重新查詢重讀已載入的範圍，
/// 資料沒有變時不回報任何變動。資料集的郵件分布在三年中，涵蓋了依識別碼分段讀取的很多段與跨段的討論串。
/// </summary>
public sealed class LocalSearchOracleTests(SyntheticDataset dataset) : IClassFixture<SyntheticDataset>
{
    private static readonly TimeSpan Offset = LocalSearchFixture.Zone.BaseUtcOffset;

    [Fact]
    public async Task Pages_follow_the_newest_matching_mail_of_each_thread_for_many_queries_scopes_and_page_sizes()
    {
        using var reader = new InlineReader(new StorageConnectionFactory(dataset.Result.Profile.DatabaseFile));
        var clock = new ManualTimeProvider(SyntheticMailOptions.DefaultOrigin);
        var feed = new ManualChangeFeed();
        var source = new ThreadListSource(reader, feed, new ZonedTime(clock, LocalSearchFixture.Zone), NullLogger<ThreadListSource>.Instance)
        {
            SearchTimeBudget = TimeSpan.FromMinutes(1),
        };
        var oracle = new Oracle(reader.Connection);
        int compared = 0;
        foreach (MailboxView scope in Scopes(reader.Connection))
        {
            foreach ((string query, Func<Oracle, IEnumerable<long>> matches) in Cases(reader.Connection))
            {
                MailboxView view = scope with { SearchText = query };
                string[] expected = oracle.Expected(view, [.. matches(oracle)]);
                foreach (int pageSize in new[] { 37, 100 })
                {
                    string[] actual = await AllPagesAsync(source, view, pageSize);
                    Assert.True(expected.SequenceEqual(actual), Difference(view, pageSize, expected, actual));
                }

                await AssertRequeryKeepsTheRangeAsync(source, feed, clock, view);
                compared += expected.Length;
            }
        }

        Assert.True(compared > 10_000, $"only {compared} threads were compared");
    }

    [Fact]
    public async Task A_page_of_one_thread_at_a_time_gives_the_same_order()
    {
        using var reader = new InlineReader(new StorageConnectionFactory(dataset.Result.Profile.DatabaseFile));
        var source = new ThreadListSource(reader, new ManualChangeFeed(), new ZonedTime(new ManualTimeProvider(SyntheticMailOptions.DefaultOrigin), LocalSearchFixture.Zone), NullLogger<ThreadListSource>.Instance)
        {
            SearchTimeBudget = TimeSpan.FromMinutes(1),
        };
        var oracle = new Oracle(reader.Connection);
        foreach ((string query, Func<Oracle, IEnumerable<long>> matches) in Cases(reader.Connection))
        {
            MailboxView view = new MailboxView(MailboxViewKind.AllMail) { SearchText = query };
            string[] expected = [.. oracle.Expected(view, [.. matches(oracle)]).Take(40)];
            string[] actual = await AllPagesAsync(source, view, pageSize: 1, limit: 40);
            Assert.True(expected.SequenceEqual(actual), Difference(view, 1, expected, actual));
        }
    }

    /// <summary>載入前兩頁之後讓資料沒有改變的變更集觸發重新查詢：重讀的範圍與之後是否還有都相同，所以沒有任何變動。</summary>
    private static async Task AssertRequeryKeepsTheRangeAsync(ThreadListSource source, ManualChangeFeed feed, ManualTimeProvider clock, MailboxView view)
    {
        using var query = (ISearchThreadListQuery)source.Open(view);
        var changes = new List<ThreadListChange>();
        query.Changed += (_, change) => changes.Add(change);
        if ((await query.LoadMoreAsync(37, TestContext.Current.CancellationToken)).HasMore)
        {
            await query.LoadMoreAsync(37, TestContext.Current.CancellationToken);
        }

        feed.Publish(new ChangeSet(1, ChangeOrigin.Sync, [new AccountId(1)], [], [], []));
        clock.Advance(TimeSpan.FromMilliseconds(200));

        Assert.True(changes.Count == 0, $"«{view.SearchText}» in {view.Kind} {view.Account?.Value} {view.Folder?.Value}: the re-query reported a change");
    }

    private static async Task<string[]> AllPagesAsync(ThreadListSource source, MailboxView view, int pageSize, int limit = int.MaxValue)
    {
        using var query = (ISearchThreadListQuery)source.Open(view);
        var items = new List<ThreadSummary>();
        ThreadListPage page;
        do
        {
            page = await query.LoadMoreAsync(pageSize, TestContext.Current.CancellationToken);
            Assert.Equal(SearchResultState.Completed, query.Status.State);
            items.AddRange(page.Items);
        }
        while (page.HasMore && items.Count < limit);

        Assert.Equal(items.Count, items.Select(i => i.Id).Distinct().Count());
        return [.. items.Take(limit).Select(i => Describe(i.Id.Value, i.LastActivity.ToUnixTimeMilliseconds(), i.Snippet))];
    }

    private static string Describe(long thread, long at, string? snippet) => string.Create(CultureInfo.InvariantCulture, $"{thread}@{at} «{snippet}»");

    private static string Difference(MailboxView view, int pageSize, string[] expected, string[] actual)
    {
        int at = Enumerable.Range(0, Math.Min(expected.Length, actual.Length)).FirstOrDefault(i => expected[i] != actual[i], Math.Min(expected.Length, actual.Length));
        return $"«{view.SearchText}» in {view.Kind} {view.Account?.Value} {view.Folder?.Value} filter {view.Filter} trash {view.SearchIncludesTrashAndSpam}, page size {pageSize}: "
            + $"{expected.Length} expected, {actual.Length} actual; first difference at {at}: {expected.ElementAtOrDefault(at)} / {actual.ElementAtOrDefault(at)}";
    }

    /// <summary>每個查詢與它符合的郵件（以答案的基本運算組成，與查詢的解析無關）。</summary>
    private static (string Query, Func<Oracle, IEnumerable<long>> Matches)[] Cases(SqliteConnection connection)
    {
        long Day(int year, int month, int day) => new DateTimeOffset(year, month, day, 0, 0, 0, Offset).ToUnixTimeMilliseconds();
        var today = new DateOnly(2026, 12, 1);
        long DaysAgo(int days) => Day(today.AddDays(-days).Year, today.AddDays(-days).Month, today.AddDays(-days).Day);
        string account = Oracle.Scalar<string>(connection, "SELECT address FROM account ORDER BY id DESC LIMIT 1");
        long accountId = Oracle.Scalar<long>(connection, "SELECT id FROM account ORDER BY id DESC LIMIT 1");

        return
        [
            ("會", o => o.Text("會")),
            ("會議", o => o.Text("會議")),
            ("報價", o => o.Text("報價")),
            ("報價單", o => o.Text("報價單")),
            ("請參考附件", o => o.Text("請參考附件")),
            ("Q3報價", o => o.Text("Q3報價")),
            ("invoice", o => o.Text("invoice")),
            ("麒麟獸", o => o.Text("麒麟獸")),
            ("會議 invoice", o => o.Text("會議").Intersect(o.Text("invoice"))),
            ("會議 OR invoice", o => o.Text("會議").Union(o.Text("invoice"))),
            ("-會議", o => o.All.Except(o.Text("會議"))),
            ("is:unread", o => o.Where("m.is_unread = 1")),
            ("is:starred", o => o.Where("m.is_starred = 1")),
            ("is:draft", o => o.Where("m.is_draft = 1")),
            ("has:attachment 報價", o => o.Where("m.has_attachments = 1").Intersect(o.Text("報價"))),
            ("larger:20k", o => o.Where("m.size IS NOT NULL AND m.size > 20480")),
            ("before:2025-06-01", o => o.Where($"m.received_at < {Day(2025, 6, 1)}")),
            ("after:2026-06-01 會議", o => o.Where($"m.received_at >= {Day(2026, 6, 1)}").Intersect(o.Text("會議"))),
            ("older_than:2y 會", o => o.Where($"m.received_at < {Day(2024, 12, 1)}").Intersect(o.Text("會"))),
            ("newer_than:30d", o => o.Where($"m.received_at >= {DaysAgo(30)}")),
            ("-is:unread -會", o => o.All.Except(o.Where("m.is_unread = 1")).Except(o.Text("會"))),
            ("(報價 OR 發票) -is:read", o => o.Text("報價").Union(o.Text("發票")).Except(o.Where("m.is_unread = 0"))),
            ($"account:{account} 會議", o => o.Where($"m.account_id = {accountId}").Intersect(o.Text("會議"))),
        ];
    }

    private static MailboxView[] Scopes(SqliteConnection connection)
    {
        long[] accounts = [.. Oracle.Rows(connection, "SELECT id FROM account ORDER BY id", r => r.GetInt64(0))];
        long inbox = Oracle.Scalar<long>(connection, $"SELECT id FROM folder WHERE role = 'inbox' AND account_id = {accounts[^1]}");
        long label = Oracle.Scalar<long>(connection, "SELECT id FROM folder WHERE kind = 'label' AND role = 'general' ORDER BY id LIMIT 1");
        long labelAccount = Oracle.Scalar<long>(connection, $"SELECT account_id FROM folder WHERE id = {label}");
        long trash = Oracle.Scalar<long>(connection, $"SELECT id FROM folder WHERE role = 'trash' AND account_id = {accounts[^1]}");
        return
        [
            new(MailboxViewKind.AllMail),
            new(MailboxViewKind.UnifiedInbox),
            new(MailboxViewKind.Sent),
            new(MailboxViewKind.Drafts),
            new(MailboxViewKind.Starred),
            new(MailboxViewKind.AllMail, new AccountId(accounts[0])),
            new(MailboxViewKind.Folder, new AccountId(accounts[^1]), new FolderId(inbox)),
            new(MailboxViewKind.Label, new AccountId(labelAccount), new FolderId(label)),
            new(MailboxViewKind.Folder, new AccountId(accounts[^1]), new FolderId(trash)),
            new MailboxView(MailboxViewKind.AllMail) { SearchIncludesTrashAndSpam = true },
            new MailboxView(MailboxViewKind.AllMail) { Filter = ThreadFilter.Unread },
            new MailboxView(MailboxViewKind.UnifiedInbox) { Filter = ThreadFilter.Starred },
            new MailboxView(MailboxViewKind.AllMail) { Filter = ThreadFilter.HasAttachments },
        ];
    }

    /// <summary>
    /// 獨立算出的答案：參與的郵件（存在、不是被取代的草稿伺服器副本、討論串在範圍的集合中而且成員關係符合篩選，
    /// 範圍不含垃圾桶與垃圾郵件時只有可見的郵件）中符合的郵件，依討論串取最新一封。
    /// </summary>
    private sealed class Oracle(SqliteConnection connection)
    {
        private readonly Dictionary<string, HashSet<long>> _text = [];

        public IEnumerable<long> All => Where("1");

        public HashSet<long> Text(string word)
        {
            if (!_text.TryGetValue(word, out HashSet<long>? ids))
            {
                ids = [.. SearchQuery.FindMessages(connection, null, word, int.MaxValue).Select(m => m.Value)];
                _text[word] = ids;
            }

            return ids;
        }

        public List<long> Where(string condition) => Rows(connection, "SELECT m.id FROM message m WHERE " + condition, r => r.GetInt64(0));

        public string[] Expected(MailboxView view, HashSet<long> matches)
        {
            string role = view.Kind switch
            {
                MailboxViewKind.AllMail => "all_mail",
                MailboxViewKind.UnifiedInbox => "inbox",
                MailboxViewKind.Sent => "sent",
                MailboxViewKind.Drafts => "drafts",
                MailboxViewKind.Starred => "starred",
                _ => string.Empty,
            };
            string account = view.Account is { } a ? string.Create(CultureInfo.InvariantCulture, $" AND account_id = {a.Value}") : string.Empty;
            List<long> scope = role.Length > 0
                ? Rows(connection, $"SELECT id FROM folder WHERE role = '{role}'{account}", r => r.GetInt64(0))
                : [view.Folder!.Value.Value];
            if (view.SearchIncludesTrashAndSpam)
            {
                scope.AddRange(Rows(connection, $"SELECT id FROM folder WHERE role IN ('trash', 'junk'){account}", r => r.GetInt64(0)));
            }

            string ids = "[" + string.Join(',', scope) + "]";
            bool visibleOnly = !view.SearchIncludesTrashAndSpam
                && Scalar<long>(connection, $"SELECT count(*) FROM folder WHERE id IN (SELECT value FROM json_each('{ids}')) AND role IN ('trash', 'junk')") == 0;
            string filter = view.Filter switch
            {
                ThreadFilter.Unread => " AND unread_count > 0",
                ThreadFilter.Starred => " AND is_starred = 1",
                ThreadFilter.HasAttachments => " AND has_attachments = 1",
                _ => string.Empty,
            };
            List<(long Id, long Thread, long At, string? Snippet)> candidates = Rows(
                connection,
                "SELECT m.id, m.thread_id, m.received_at, m.snippet FROM message m WHERE m.orphaned_at IS NULL AND m.is_superseded = 0"
                + (visibleOnly ? " AND m.is_visible = 1" : string.Empty)
                + $" AND m.thread_id IN (SELECT thread_id FROM thread_folder WHERE folder_id IN (SELECT value FROM json_each('{ids}')){filter})",
                r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.IsDBNull(3) ? null : r.GetString(3)));
            return
            [
                .. candidates
                    .Where(c => matches.Contains(c.Id))
                    .GroupBy(c => c.Thread)
                    .Select(g => g.OrderByDescending(c => c.At).ThenByDescending(c => c.Id).First())
                    .OrderByDescending(c => c.At)
                    .ThenByDescending(c => c.Thread)
                    .Select(c => Describe(c.Thread, c.At, c.Snippet)),
            ];
        }

        public static T Scalar<T>(SqliteConnection connection, string sql) => Rows(connection, sql, r => r.GetFieldValue<T>(0))[0];

        public static List<T> Rows<T>(SqliteConnection connection, string sql, Func<SqliteDataReader, T> map)
        {
            using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // 測試中的常數 SQL 與數字
            command.CommandText = sql;
#pragma warning restore CA2100
            using SqliteDataReader reader = command.ExecuteReader();
            var rows = new List<T>();
            while (reader.Read())
            {
                rows.Add(map(reader));
            }

            return rows;
        }
    }

    /// <summary>在呼叫端的執行緒上、同一條唯讀連線上立即執行讀取，重新查詢因此在推進時間的呼叫中完成。</summary>
    private sealed class InlineReader(StorageConnectionFactory connections) : IStorageReader, IDisposable
    {
        public SqliteConnection Connection { get; } = connections.OpenReadConnection();

        public Task<T> ReadAsync<T>(Func<SqliteConnection, SqliteTransaction, T> query, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using SqliteTransaction transaction = Connection.BeginTransaction(deferred: true);
            T result = query(Connection, transaction);
            transaction.Commit();
            return Task.FromResult(result);
        }

        public void Dispose() => Connection.Dispose();
    }

    /// <summary>由測試發布的變更集。</summary>
    private sealed class ManualChangeFeed : IChangeSetFeed
    {
        private readonly List<Action<ChangeSet>> _handlers = [];

        public IDisposable Subscribe(Action<ChangeSet> handler)
        {
            _handlers.Add(handler);
            return new Subscription(() => _handlers.Remove(handler));
        }

        public void Publish(ChangeSet changes)
        {
            foreach (Action<ChangeSet> handler in _handlers.ToArray())
            {
                handler(changes);
            }
        }

        private sealed class Subscription(Action dispose) : IDisposable
        {
            public void Dispose() => dispose();
        }
    }
}
