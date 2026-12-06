using System.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Tests.SyntheticMail;
using MailDesk.SyntheticMail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 粗略的本機搜尋量測：以合成資料產生器寫入一萬或十萬封郵件（三個帳號、內文與全文索引都經由產品的寫入路徑）的 WAL 檔案資料庫，
/// 再經由真正的讀取端與清單來源量測：
/// <list type="bullet">
/// <item>搜尋第一頁（100 個討論串）的時間。冷：每次以新的讀取端（新的連線，SQLite 頁快取是空的；作業系統的檔案快取通常已熱）；
/// 暖：同一個讀取端暖身後的中位數與 p95。</item>
/// <item>從開啟到涵蓋範圍送達的時間（每次以新的清單來源，涵蓋範圍的快取是空的）。</item>
/// <item>取消：第一頁進行中（開始載入之後 2 毫秒）取消，到載入結束的時間。</item>
/// <item>切換範圍：一個範圍的第一頁送達之後立即釋放它、開啟另一個範圍，到新範圍的第一頁與涵蓋範圍送達的時間。</item>
/// <item>寫入：產生資料時每個交易（50 封）的時間。</item>
/// </list>
/// 只在明確要求時執行，結果寫在測試輸出：
/// <c>MailDesk.Infrastructure.Tests.exe --filter-class "*LocalSearchBenchmark" --explicit only --show-live-output on</c>。
/// 環境變數 <c>MAILDESK_BENCHMARK_PROFILES</c> 指向一個目錄時，產生的資料集保留在其中，之後的執行直接沿用
/// （同一個種子產生的資料完全相同），前後比較因此使用同一份資料庫；這時寫入的時間只在第一次產生時量得到。
/// </summary>
public sealed class LocalSearchBenchmark
{
    private const int Seed = 11;
    private const int ColdSamples = 5;
    private const int WarmSamples = 30;
    private const int Warmup = 5;
    private const int CoverageSamples = 5;
    private const int CancelSamples = 10;
    private const int SwitchRounds = 5;

    private static readonly TimeSpan CancelAfter = TimeSpan.FromMilliseconds(2);

    private static readonly (string Name, string Query)[] Queries =
    [
        ("one CJK character", "會"),
        ("two CJK characters, common", "會議"),
        ("two CJK characters", "報價"),
        ("three CJK characters", "報價單"),
        ("long CJK phrase", "請參考附件"),
        ("CJK with latin", "Q3報價"),
        ("CJK file name", "報價單.pdf"),
        ("CJK file name, other extension", "會議記錄.docx"),
        ("CJK file name field", "filename:合約草稿.pdf"),
        ("english word", "invoice"),
        ("english prefix, two characters", "PO"),
        ("two words", "會議 invoice"),
        ("negation only", "-會議"),
        ("structured only", "is:unread"),
        ("field and structured", "subject:報價 newer_than:1y"),
        ("no match", "麒麟獸"),
    ];

    [Theory(Explicit = true)]
    [InlineData(10_000)]
    [InlineData(100_000)]
    public async Task Measures_first_pages(int messages)
    {
        string? kept = Environment.GetEnvironmentVariable("MAILDESK_BENCHMARK_PROFILES");
        using var profile = new SyntheticProfile();
        string database = await DatabaseAsync(profile, kept, messages);

        var connections = new StorageConnectionFactory(database);
        MailboxView scope = new(MailboxViewKind.AllMail);
        Report("query | hits (first page) | cold median / max ms | warm median / p95 ms | coverage median / max ms");
        foreach ((string name, string query) in Queries)
        {
            MailboxView view = scope with { SearchText = query };
            var cold = new List<double>();
            int hits = 0;
            for (int i = 0; i < ColdSamples; i++)
            {
                using var reader = new StorageReader(connections);
                (double elapsed, int count) = await FirstPageAsync(Source(reader), view);
                cold.Add(elapsed);
                hits = count;
            }

            var warm = new List<double>();
            var coverage = new List<double>();
            using (var reader = new StorageReader(connections))
            {
                ThreadListSource source = Source(reader);
                for (int i = 0; i < Warmup + WarmSamples; i++)
                {
                    (double elapsed, _) = await FirstPageAsync(source, view);
                    if (i >= Warmup)
                    {
                        warm.Add(elapsed);
                    }
                }

                for (int i = 0; i < CoverageSamples; i++)
                {
                    coverage.Add((await FirstPageAndCoverageAsync(Source(reader), view)).Coverage);
                }
            }

            Report($"{name} «{query}» | {hits} | {Median(cold):F1} / {cold.Max():F1} | {Median(warm):F1} / {Percentile(warm, 0.95):F1} | {Median(coverage):F1} / {coverage.Max():F1}");
        }
    }

    [Theory(Explicit = true)]
    [InlineData(10_000)]
    [InlineData(100_000)]
    public async Task Measures_cancellation_and_scope_switching(int messages)
    {
        string? kept = Environment.GetEnvironmentVariable("MAILDESK_BENCHMARK_PROFILES");
        using var profile = new SyntheticProfile();
        string database = await DatabaseAsync(profile, kept, messages);
        var connections = new StorageConnectionFactory(database);
        await MeasureCancellationAsync(connections, new MailboxView(MailboxViewKind.AllMail));
        await MeasureScopeSwitchingAsync(connections, database);
    }

    /// <summary>
    /// 第一頁進行中取消：開始載入之後 <see cref="CancelAfter"/> 取消，量到載入結束（以取消或完成）的時間；
    /// 查詢是改善之前最慢的一種，以及改善之後第一頁最慢的幾種。
    /// </summary>
    private static async Task MeasureCancellationAsync(StorageConnectionFactory connections, MailboxView scope)
    {
        Report("cancellation: query | cancel after ms | stop median / max ms | finished before the cancel");
        using var reader = new StorageReader(connections);
        ThreadListSource source = Source(reader);
        await FirstPageAsync(source, scope with { SearchText = "暖身" });
        foreach (string query in new[] { "會", "報價", "Q3報價", "filename:合約草稿.pdf", "會議 invoice" })
        {
            TimeSpan delay = CancelAfter;
            var stops = new List<double>();
            int finished = 0;
            for (int i = 0; i < CancelSamples; i++)
            {
                using var search = (ISearchThreadListQuery)source.Open(scope with { SearchText = query });
                using var cancel = new CancellationTokenSource();
                long started = Stopwatch.GetTimestamp();
                Task<ThreadListPage> loading = search.LoadMoreAsync(100, cancel.Token).AsTask();
                SpinWait.SpinUntil(() => Stopwatch.GetElapsedTime(started) >= delay || loading.IsCompleted);
                if (loading.IsCompleted)
                {
                    finished++;
                    await loading;
                    continue;
                }

                long canceled = Stopwatch.GetTimestamp();
                await cancel.CancelAsync();
                try
                {
                    await loading;
                    finished++;
                }
                catch (OperationCanceledException)
                {
                    stops.Add(Stopwatch.GetElapsedTime(canceled).TotalMilliseconds);
                }
            }

            string stopped = stops.Count == 0 ? "-" : $"{Median(stops):F1} / {stops.Max():F1}";
            Report($"cancellation: «{query}» | {delay.TotalMilliseconds:F1} | {stopped} | {finished} of {CancelSamples}");
        }
    }

    /// <summary>
    /// 切換範圍：在一個範圍的第一頁送達後立即釋放它（它的涵蓋範圍可能還在計算）並開啟下一個範圍，
    /// 量到新範圍的第一頁與涵蓋範圍送達。每次切換使用新的清單來源，涵蓋範圍的快取是空的。
    /// </summary>
    private static async Task MeasureScopeSwitchingAsync(StorageConnectionFactory connections, string database)
    {
        long[] accounts;
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            connection.Open();
            accounts = [.. SyntheticProfile.Column<long>(connection, "SELECT id FROM account ORDER BY id")];
        }

        MailboxView[] scopes =
        [
            new(MailboxViewKind.AllMail),
            new(MailboxViewKind.UnifiedInbox),
            new(MailboxViewKind.Sent),
            new(MailboxViewKind.AllMail, new AccountId(accounts[^1])),
        ];
        Report("scope switching: query | first page median / p95 ms | coverage median / p95 ms");
        using var reader = new StorageReader(connections);
        foreach (string text in new[] { "報價", "會" })
        {
            var pages = new List<double>();
            var coverages = new List<double>();
            for (int round = 0; round < SwitchRounds; round++)
            {
                for (int i = 0; i < scopes.Length; i++)
                {
                    MailboxView from = scopes[i] with { SearchText = text };
                    MailboxView to = scopes[(i + 1) % scopes.Length] with { SearchText = text };
                    ThreadListSource source = Source(reader);
                    var previous = (ISearchThreadListQuery)source.Open(from);
                    await previous.LoadMoreAsync(100, TestContext.Current.CancellationToken);
                    long switched = Stopwatch.GetTimestamp();
                    previous.Dispose();
                    (double page, double coverage) = await FirstPageAndCoverageAsync(source, to, switched);
                    pages.Add(page);
                    coverages.Add(coverage);
                }
            }

            Report($"scope switching: «{text}» | {Median(pages):F1} / {Percentile(pages, 0.95):F1} | {Median(coverages):F1} / {Percentile(coverages, 0.95):F1}");
        }
    }

    /// <summary>產生資料集（或沿用保留的資料集）並回報寫入的時間，傳回資料庫檔案。</summary>
    private static async Task<string> DatabaseAsync(SyntheticProfile profile, string? kept, int messages)
    {
        string directory = kept is null ? profile.Directory("profile") : Path.Combine(kept, $"search-{messages}-seed{Seed}");
        ProfileLayout layout = ProfileLayout.Resolve(directory);
        if (kept is not null && File.Exists(layout.DatabaseFile))
        {
            Report($"reusing {layout.DatabaseFile}");
            return layout.DatabaseFile;
        }

        Stopwatch writing = Stopwatch.StartNew();
        SyntheticMailResult result = await SyntheticMailGenerator.GenerateAsync(
            new SyntheticMailOptions { ProfileDirectory = directory, MessageCount = messages, Seed = Seed, Overwrite = true },
            cancellationToken: TestContext.Current.CancellationToken);
        List<double> transactions = [.. result.TransactionMilliseconds];
        Report($"wrote {result.Messages} messages ({result.Threads} threads, {result.Accounts} accounts) in {writing.Elapsed.TotalSeconds:F1} s");
        Report($"write transactions (50 messages): median {Median(transactions):F1} ms, p95 {Percentile(transactions, 0.95):F1} ms, mean {transactions.Average():F1} ms");
        return result.Profile.DatabaseFile;
    }

    private static ThreadListSource Source(StorageReader reader) =>
        new(reader, new NoChanges(), TimeProvider.System, NullLogger<ThreadListSource>.Instance) { SearchTimeBudget = TimeSpan.FromMinutes(1) };

    private static async Task<(double Milliseconds, int Count)> FirstPageAsync(ThreadListSource source, MailboxView view)
    {
        long started = Stopwatch.GetTimestamp();
        using var query = (ISearchThreadListQuery)source.Open(view);
        ThreadListPage page = await query.LoadMoreAsync(100, TestContext.Current.CancellationToken);
        double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        Assert.Equal(SearchResultState.Completed, query.Status.State);
        return (elapsed, page.Items.Count);
    }

    /// <summary>開啟、載入第一頁並等待涵蓋範圍；兩個時間都從 <paramref name="started"/>（省略時是開啟之前）算起。</summary>
    private static async Task<(double Page, double Coverage)> FirstPageAndCoverageAsync(ThreadListSource source, MailboxView view, long? started = null)
    {
        long from = started ?? Stopwatch.GetTimestamp();
        using var query = (ISearchThreadListQuery)source.Open(view);
        var covered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        query.StatusChanged += (_, status) =>
        {
            if (status.Coverage is not null)
            {
                covered.TrySetResult();
            }
        };
        await query.LoadMoreAsync(100, TestContext.Current.CancellationToken);
        double page = Stopwatch.GetElapsedTime(from).TotalMilliseconds;
        if (query.Status.Coverage is null)
        {
            await covered.Task.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        }

        return (page, Stopwatch.GetElapsedTime(from).TotalMilliseconds);
    }

    private static double Median(List<double> values) => Percentile(values, 0.5);

    private static double Percentile(List<double> values, double rank)
    {
        double[] sorted = [.. values.Order()];
        return sorted[Math.Clamp((int)Math.Ceiling(rank * sorted.Length) - 1, 0, sorted.Length - 1)];
    }

    private static void Report(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    /// <summary>量測期間沒有寫入，不需要變更集。</summary>
    private sealed class NoChanges : IChangeSetFeed
    {
        public IDisposable Subscribe(Action<ChangeSet> handler) => new Subscription();

        private sealed class Subscription : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
