using System.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Tests.SyntheticMail;
using MailDesk.SyntheticMail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 粗略的本機搜尋量測：以合成資料產生器寫入一萬封郵件（三個帳號、內文與全文索引都經由產品的寫入路徑）的 WAL 檔案資料庫，
/// 再經由真正的讀取端與清單來源量測搜尋第一頁（100 個討論串，含涵蓋範圍）的時間。
/// 冷：每次以新的讀取端（新的連線，SQLite 頁快取是空的；作業系統的檔案快取通常已熱）；暖：同一個讀取端暖身後的中位數與 p95。
/// 只在明確要求時執行，結果寫在測試輸出：
/// <c>MailDesk.Infrastructure.Tests.exe --filter-class "*LocalSearchBenchmark" --explicit only --show-live-output on</c>。
/// </summary>
public sealed class LocalSearchBenchmark
{
    private const int Messages = 10_000;
    private const int ColdSamples = 5;
    private const int WarmSamples = 30;
    private const int Warmup = 5;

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

    [Fact(Explicit = true)]
    public async Task Measures_first_pages_over_ten_thousand_messages()
    {
        using var profile = new SyntheticProfile();
        Stopwatch writing = Stopwatch.StartNew();
        SyntheticMailResult result = await profile.GenerateAsync(Messages, seed: 11);
        Report($"wrote {result.Messages} messages ({result.Threads} threads, {result.Accounts} accounts) in {writing.Elapsed.TotalSeconds:F1} s");

        var connections = new StorageConnectionFactory(result.Profile.DatabaseFile);
        MailboxView scope = new(MailboxViewKind.AllMail);
        Report("query | hits (first page) | cold median / max ms | warm median / p95 ms");
        foreach ((string name, string query) in Queries)
        {
            var cold = new List<double>();
            int hits = 0;
            for (int i = 0; i < ColdSamples; i++)
            {
                using var reader = new StorageReader(connections);
                (double elapsed, int count) = await FirstPageAsync(Source(reader), scope with { SearchText = query });
                cold.Add(elapsed);
                hits = count;
            }

            var warm = new List<double>();
            using (var reader = new StorageReader(connections))
            {
                ThreadListSource source = Source(reader);
                for (int i = 0; i < Warmup + WarmSamples; i++)
                {
                    (double elapsed, _) = await FirstPageAsync(source, scope with { SearchText = query });
                    if (i >= Warmup)
                    {
                        warm.Add(elapsed);
                    }
                }
            }

            Report($"{name} «{query}» | {hits} | {Median(cold):F1} / {cold.Max():F1} | {Median(warm):F1} / {Percentile(warm, 0.95):F1}");
        }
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
