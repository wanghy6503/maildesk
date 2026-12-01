using System.Diagnostics;
using MailDesk.PerfLab.Corpus;
using MailDesk.PerfLab.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.PerfLab.Scenarios;

/// <summary>
/// WAL 下單一寫入者的持續寫入量，以及另一條唯讀連線在寫入者忙碌時的查詢延遲。
/// 同時觀察 WAL 檔案大小與自動檢查點的效果。
/// </summary>
internal static class WalScenario
{
    private const string ListQuery = """
        SELECT id, subject, sender, received_at, is_read FROM messages
        WHERE folder_id = $folder AND received_at < $before
        ORDER BY received_at DESC, id DESC LIMIT 50
        """;

    private const string UnigramByDate = """
        SELECT m.id, m.subject, m.sender, m.received_at FROM messages m
        WHERE m.id IN (SELECT rowid FROM fts_uni WHERE fts_uni MATCH $q)
        ORDER BY m.received_at DESC LIMIT 50
        """;

    /// <summary>識別碼依時間遞增時，FTS5 可直接依 rowid 由新到舊列舉，取滿 50 筆即停止，不必先取出全部命中。</summary>
    private const string UnigramByRowid = """
        SELECT m.id, m.subject, m.sender, m.received_at FROM messages m
        JOIN (SELECT rowid FROM fts_uni WHERE fts_uni MATCH $q ORDER BY rowid DESC LIMIT 50) f ON m.id = f.rowid
        """;

    private const string LatinByDate = """
        SELECT m.id, m.subject, m.sender, m.received_at FROM messages m
        WHERE m.id IN (SELECT rowid FROM fts_latin WHERE fts_latin MATCH $q)
        ORDER BY m.received_at DESC LIMIT 50
        """;

    private const SearchIndexes Recommended = SearchIndexes.Unigram | SearchIndexes.LatinTrigram;

    private static readonly (string Name, SearchIndexes Indexes)[] Configurations =
    [
        ("base + unigram + non-CJK trigram", Recommended),
        ("base + trigram", SearchIndexes.Trigram),
    ];

    public static void Run(LabContext context, ReportSection section)
    {
        int scale = context.Options.Full ? 3 : 1;
        TimeSpan phaseLength = TimeSpan.FromSeconds(context.Options.Full ? 8 : 3);
        section.Note("Writer: one connection, BEGIN IMMEDIATE ... COMMIT, WAL, synchronous=NORMAL, foreign_keys=ON, busy_timeout=5000, default wal_autocheckpoint (1000 pages).");
        section.Note("Messages are generated before timing starts; each row is a messages row, a message_text row and the listed FTS index entries.");
        section.Note("WAL size is sampled every 5 ms from the -wal file; without journal_size_limit the file is reused from the start after a checkpoint but never shrinks.");
        section.Note("Reader: a separate read-only connection looping over a keyset list page (folder, 50 rows), a unigram search for 會議 (newest 50 by date, and newest 50 by rowid) and a non-CJK trigram search for invoice (newest 50 by date). The writer maintains unigram + non-CJK trigram.");

        foreach (int size in context.Options.Sizes)
        {
            Dataset dataset = context.Dataset(size);
            using SqliteConnection connection = Db.OpenWriter(dataset.Path);

            LabContext.Progress($"  {size}: write throughput");
            ReportTable throughput = section.Table($"{size:N0} messages: sustained insert throughput", "Configuration", "Rows per transaction",
                "Transactions", "Rows/s", "Tx median ms", "Tx p95 ms", "Tx max ms", "Max WAL (MB)", "Passive checkpoint after run: WAL frames / checkpointed");
            foreach ((string name, SearchIndexes indexes) in Configurations.Where(c => dataset.HasTrigram || !c.Indexes.HasFlag(SearchIndexes.Trigram)))
            {
                foreach ((int perTransaction, int rows) in new[] { (1, 200 * scale), (50, 1000 * scale), (500, 2000 * scale) })
                {
                    MailMessage[] messages = [.. Enumerable.Range(0, rows).Select(_ => dataset.NewMessage())];
                    using var writer = new MessageWriter(connection, indexes);
                    using var wal = new WalSampler(dataset.Path);
                    var latencies = new List<double>();
                    long start = Stopwatch.GetTimestamp();
                    for (int i = 0; i < rows; i += perTransaction)
                    {
                        int first = i;
                        latencies.Add(Measure.Milliseconds(() => WriteBatch(writer, messages, first, perTransaction)));
                    }

                    double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
                    LatencyStats stats = LatencyStats.From(latencies);
                    throughput.Add(name, perTransaction, latencies.Count, rows / seconds, stats.Median, stats.P95, stats.Max,
                        wal.MaxBytes / 1024d / 1024d, WalFrames(connection));
                }
            }

            LabContext.Progress($"  {size}: concurrent reader");
            Concurrency(section, dataset, connection, phaseLength, scale);
            Db.Execute(connection, "PRAGMA wal_checkpoint(TRUNCATE)");
        }
    }

    private static void Concurrency(ReportSection section, Dataset dataset, SqliteConnection connection, TimeSpan phaseLength, int scale)
    {
        string[] phases = ["reader alone", "writer busy, 50 rows/tx", "writer busy, 500 rows/tx"];
        int phase = 0;
        bool stop = false;
        var samples = new List<(int Phase, string Query, double Ms)>();
        var walMax = new long[phases.Length];

        Thread reader = new(() =>
        {
            using SqliteConnection readOnly = Db.OpenReader(dataset.Path);
            using SqliteCommand list = Db.Command(readOnly, ListQuery, ("$folder", MailCorpus.NarrowFolderId), ("$before", 0L));
            string meeting = SearchSchema.Phrase(SearchSchema.Segment("會議"));
            using SqliteCommand byDate = Db.Command(readOnly, UnigramByDate, ("$q", meeting));
            using SqliteCommand byRowid = Db.Command(readOnly, UnigramByRowid, ("$q", meeting));
            using SqliteCommand latin = Db.Command(readOnly, LatinByDate, ("$q", SearchSchema.Phrase("invoice")));
            var random = new Random(7);
            long from = MailCorpus.Start.ToUnixTimeSeconds();
            long to = (MailCorpus.Start + MailCorpus.Span).ToUnixTimeSeconds();
            while (!Volatile.Read(ref stop))
            {
                int current = Volatile.Read(ref phase);
                list.Parameters["$before"].Value = random.NextInt64(from, to);
                samples.Add((current, "list page", Measure.Milliseconds(() => Drain(list))));
                samples.Add((current, "unigram 會議, newest 50 by date", Measure.Milliseconds(() => Drain(byDate))));
                samples.Add((current, "unigram 會議, newest 50 by rowid", Measure.Milliseconds(() => Drain(byRowid))));
                samples.Add((current, "non-CJK trigram invoice, newest 50 by date", Measure.Milliseconds(() => Drain(latin))));
            }
        })
        { IsBackground = true };

        var writerLatencies = new List<(int Phase, double Ms, int Rows)>();
        using (var wal = new WalSampler(dataset.Path))
        using (var writer = new MessageWriter(connection, Recommended))
        {
            reader.Start();
            Thread.Sleep(phaseLength / 2);
            walMax[0] = wal.TakeMax();

            foreach ((int phaseIndex, int perTransaction) in new[] { (1, 50), (2, 500) })
            {
                MailMessage[] pool = [.. Enumerable.Range(0, 6000 * scale).Select(_ => dataset.NewMessage())];
                Volatile.Write(ref phase, phaseIndex);
                long start = Stopwatch.GetTimestamp();
                int next = 0;
                while (Stopwatch.GetElapsedTime(start) < phaseLength && next + perTransaction <= pool.Length)
                {
                    int first = next;
                    writerLatencies.Add((phaseIndex, Measure.Milliseconds(() => WriteBatch(writer, pool, first, perTransaction)), perTransaction));
                    next += perTransaction;
                }

                walMax[phaseIndex] = wal.TakeMax();
            }

            Volatile.Write(ref stop, true);
            reader.Join();
        }

        ReportTable readerTable = section.Table($"{dataset.Size:N0} messages: reader latency while the writer is busy",
            "Phase", "Query", "n", "Median ms", "p95 ms", "Max ms");
        foreach (IGrouping<(int Phase, string Query), (int Phase, string Query, double Ms)> group in samples.GroupBy(s => (s.Phase, s.Query)).OrderBy(g => g.Key.Phase))
        {
            LatencyStats stats = LatencyStats.From([.. group.Select(s => s.Ms)]);
            readerTable.Add(phases[group.Key.Phase], group.Key.Query, stats.Count, stats.Median, stats.P95, stats.Max);
        }

        ReportTable writerTable = section.Table($"{dataset.Size:N0} messages: writer during the concurrent phases", "Phase", "Transactions",
            "Rows/s", "Tx median ms", "Tx p95 ms", "Tx max ms", "Max WAL (MB)");
        writerTable.Add(phases[0], 0, 0, null, null, null, walMax[0] / 1024d / 1024d);
        foreach (int p in new[] { 1, 2 })
        {
            List<(int Phase, double Ms, int Rows)> rows = [.. writerLatencies.Where(w => w.Phase == p)];
            LatencyStats stats = LatencyStats.From([.. rows.Select(r => r.Ms)]);
            writerTable.Add(phases[p], rows.Count, rows.Sum(r => r.Rows) / (rows.Sum(r => r.Ms) / 1000), stats.Median, stats.P95, stats.Max,
                walMax[p] / 1024d / 1024d);
        }

        // 讀取者一直有查詢在進行時，WAL 無法從頭重用，只能一直變長；讀取者停下後的被動檢查點才能全部寫回
        section.Note($"{dataset.Size:N0} messages: passive checkpoint after the concurrent run, reader stopped (WAL frames / checkpointed): {WalFrames(connection)}; -wal file size then {new FileInfo(dataset.Path + "-wal").Length / 1024d / 1024d:0.0} MB until wal_checkpoint(TRUNCATE).");
    }

    private static void WriteBatch(MessageWriter writer, MailMessage[] messages, int first, int count)
    {
        writer.Begin();
        for (int i = first; i < Math.Min(messages.Length, first + count); i++)
        {
            writer.Insert(messages[i]);
        }

        writer.Commit();
    }

    private static void Drain(SqliteCommand command)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
        }
    }

    /// <summary>執行一次被動檢查點，回傳「WAL 中的頁框數 / 其中已寫回主檔的頁框數」；被動檢查點不等待讀取者，也不會阻擋寫入。</summary>
    private static string WalFrames(SqliteConnection connection)
    {
        object?[] row = Db.Rows(connection, "PRAGMA wal_checkpoint(PASSIVE)")[0];
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{row[1]} / {row[2]}");
    }

    /// <summary>在背景定期讀取 -wal 檔案大小並記錄最大值。</summary>
    private sealed class WalSampler : IDisposable
    {
        private readonly string _walPath;
        private readonly Thread _thread;
        private long _max;
        private bool _stop;

        public WalSampler(string databasePath)
        {
            _walPath = databasePath + "-wal";
            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();
        }

        public long MaxBytes => Interlocked.Read(ref _max);

        public long TakeMax() => Interlocked.Exchange(ref _max, 0);

        public void Dispose()
        {
            Volatile.Write(ref _stop, true);
            _thread.Join();
        }

        private void Loop()
        {
            while (!Volatile.Read(ref _stop))
            {
                var file = new FileInfo(_walPath);
                long length = file.Exists ? file.Length : 0;
                long seen;
                while (length > (seen = Interlocked.Read(ref _max)) && Interlocked.CompareExchange(ref _max, length, seen) != seen)
                {
                }

                Thread.Sleep(5);
            }
        }
    }
}
