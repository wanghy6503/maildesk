using System.Diagnostics;
using System.Text;
using MailDesk.PerfLab.Corpus;
using MailDesk.PerfLab.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.PerfLab.Scenarios;

/// <summary>
/// 產生合成郵件並逐一建立各種索引，記錄建置時間與磁碟空間。
/// 資料以每批一個交易寫入，與實際同步時分批提交的方式相同；每一步之後做完整檢查點再量檔案大小。
/// </summary>
internal static class IndexBuildScenario
{
    private const int BaseBatch = 1000;
    private const int IndexBatch = 5000;

    public static void Run(LabContext context, ReportSection section)
    {
        ReportTable corpusTable = section.Table("Corpus", "Messages", "Avg subject chars", "Body chars median", "Body chars p95",
            "Body chars max", "Indexed text (MB UTF-8)", "Narrow scope candidates");
        ReportTable buildTable = section.Table("Build steps", "Messages", "Step", "Seconds", "Messages/s", "Database file after step (MB)",
            "Added by step (MB)", "FTS index payload (MB)");
        ReportTable plantedTable = section.Table("Planted term frequencies (ground truth)", "Messages", "Term", "Target fraction", "Messages containing");

        section.Note("Size is page_count x page_size after PRAGMA wal_checkpoint(TRUNCATE); 'payload' is the sum of FTS5 segment blobs in the <table>_data shadow table.");
        section.Note("Base rows are written 1,000 per transaction; FTS indexes are filled 5,000 rows per transaction from message_text.");

        foreach (int size in context.Options.Sizes)
        {
            string path = Path.Combine(context.WorkDirectory, $"maildesk-perf-{size}.db");
            var corpus = new MailCorpus(size, context.Options.Seed);
            var truth = new GroundTruth(StandardQueries.All);
            var dataset = new Dataset(size, path, corpus, truth);
            context.Datasets[size] = dataset;

            using SqliteConnection connection = Db.OpenWriter(path);
            Db.Execute(connection, SearchSchema.Base);

            LabContext.Progress($"  {size}: generating and inserting base rows");
            var stats = new CorpusStats();
            double generationMs = 0;
            double seconds = Seconds(() =>
            {
                using var writer = new MessageWriter(connection, SearchIndexes.None);
                for (int start = 0; start < size; start += BaseBatch)
                {
                    // 每封郵件有自己的種子，可以平行產生；寫入仍由單一連線依序進行
                    long t0 = Stopwatch.GetTimestamp();
                    (MailMessage Message, SearchQuery[] Matches)[] batch = [.. Enumerable.Range(start, Math.Min(BaseBatch, size - start))
                        .AsParallel().AsOrdered().Select(corpus.Create).Select(m => (m, truth.Match(m)))];
                    foreach ((MailMessage message, SearchQuery[] matches) in batch)
                    {
                        truth.Record(message, matches);
                        stats.Observe(message);
                    }

                    generationMs += Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                    writer.Begin();
                    foreach ((MailMessage message, _) in batch)
                    {
                        writer.Insert(message);
                    }

                    writer.Commit();
                }
            });
            long previous = Db.CheckpointAndMeasure(connection);
            buildTable.Add(size, "base tables (generation excluded)", seconds - (generationMs / 1000), size / (seconds - (generationMs / 1000)), Mb(previous), Mb(previous), null);
            buildTable.Add(size, "  synthetic generation + ground truth (C#, generation parallel)", generationMs / 1000, size / (generationMs / 1000), null, null, null);
            corpusTable.Add(size, stats.AverageSubject, stats.BodyMedian, stats.BodyP95, stats.BodyMax, stats.Utf8Bytes / 1024d / 1024d, truth.NarrowCandidates);
            foreach (PlantedTerm planted in MailCorpus.PlantedTerms)
            {
                plantedTable.Add(size, planted.Term, planted.Fraction, truth.All[planted.Term].Count);
            }

            LabContext.Progress($"  {size}: unigram index");
            Db.Execute(connection, SearchSchema.Unigram);
            double transformMs = 0;
            seconds = Seconds(() => transformMs = FillTransformed(connection, size, "fts_uni", SearchSchema.Segment));
            previous = AddStep(buildTable, connection, size, "unigram (contentless_delete, NFKC + per-CJK-character)", seconds, previous, "fts_uni");
            buildTable.Add(size, "  of which NFKC + segmentation in C#", transformMs / 1000, size / (transformMs / 1000), null, null, null);

            LabContext.Progress($"  {size}: non-CJK trigram index");
            Db.Execute(connection, SearchSchema.LatinTrigram);
            seconds = Seconds(() => transformMs = FillTransformed(connection, size, "fts_latin", SearchSchema.LatinText));
            previous = AddStep(buildTable, connection, size, "non-CJK trigram (contentless_delete, NFKC, CJK removed)", seconds, previous, "fts_latin");
            buildTable.Add(size, "  of which NFKC + CJK removal in C#", transformMs / 1000, size / (transformMs / 1000), null, null, null);

            if (!context.Options.IncludesFullTrigram(size))
            {
                continue;
            }

            LabContext.Progress($"  {size}: trigram index");
            Db.Execute(connection, SearchSchema.Trigram);
            seconds = Seconds(() => FillFromText(connection, size, "fts_tri"));
            previous = AddStep(buildTable, connection, size, "trigram (detail=full, external content)", seconds, previous, "fts_tri");
            dataset.HasTrigram = true;

            if (context.Options.Full)
            {
                LabContext.Progress($"  {size}: trigram detail=none index");
                Db.Execute(connection, SearchSchema.TrigramDetailNone);
                seconds = Seconds(() => FillFromText(connection, size, "fts_tri_none"));
                AddStep(buildTable, connection, size, "trigram (detail=none)", seconds, previous, "fts_tri_none");
                dataset.HasTrigramDetailNone = true;
            }
        }
    }

    private static void FillFromText(SqliteConnection connection, int size, string table)
    {
        using SqliteCommand fill = Db.Command(connection,
            $"INSERT INTO {table}(rowid, subject, sender, recipients, body) SELECT id, subject, sender, recipients, body FROM message_text WHERE id > $from AND id <= $to");
        for (int from = 0; from < size; from += IndexBatch)
        {
            Db.Execute(connection, "BEGIN IMMEDIATE");
            fill.Parameters.Clear();
            fill.Parameters.AddWithValue("$from", from);
            fill.Parameters.AddWithValue("$to", from + IndexBatch);
            fill.ExecuteNonQuery();
            Db.Execute(connection, "COMMIT");
        }
    }

    private static double FillTransformed(SqliteConnection connection, int size, string table, Func<string, string> transform)
    {
        double transformMs = 0;
        using SqliteCommand read = Db.Command(connection,
            "SELECT id, subject, sender, recipients, body FROM message_text WHERE id > $from AND id <= $to ORDER BY id");
        using SqliteCommand insert = Db.Command(connection,
            $"INSERT INTO {table}(rowid, subject, sender, recipients, body) VALUES($id, $s, $f, $r, $b)");
        for (int from = 0; from < size; from += IndexBatch)
        {
            var rows = new List<(long Id, string S, string F, string R, string B)>(IndexBatch);
            read.Parameters.Clear();
            read.Parameters.AddWithValue("$from", from);
            read.Parameters.AddWithValue("$to", from + IndexBatch);
            using (SqliteDataReader reader = read.ExecuteReader())
            {
                while (reader.Read())
                {
                    long t0 = Stopwatch.GetTimestamp();
                    rows.Add((reader.GetInt64(0), transform(reader.GetString(1)), transform(reader.GetString(2)),
                        transform(reader.GetString(3)), transform(reader.GetString(4))));
                    transformMs += Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                }
            }

            Db.Execute(connection, "BEGIN IMMEDIATE");
            foreach ((long id, string s, string f, string r, string b) in rows)
            {
                insert.Parameters.Clear();
                insert.Parameters.AddWithValue("$id", id);
                insert.Parameters.AddWithValue("$s", s);
                insert.Parameters.AddWithValue("$f", f);
                insert.Parameters.AddWithValue("$r", r);
                insert.Parameters.AddWithValue("$b", b);
                insert.ExecuteNonQuery();
            }

            Db.Execute(connection, "COMMIT");
        }

        return transformMs;
    }

    private static long AddStep(ReportTable table, SqliteConnection connection, int size, string step, double seconds, long previous, string ftsTable)
    {
        long now = Db.CheckpointAndMeasure(connection);
        long payload = Db.Scalar<long>(connection, $"SELECT coalesce(sum(length(block)), 0) FROM {ftsTable}_data");
        table.Add(size, step, seconds, size / seconds, Mb(now), Mb(now - previous), Mb(payload));
        return now;
    }

    private static double Seconds(Action action) => Measure.Milliseconds(action) / 1000;

    private static double Mb(long bytes) => bytes / 1024d / 1024d;

    private sealed class CorpusStats
    {
        private readonly List<int> _bodyLengths = [];
        private long _subjectChars;

        public long Utf8Bytes { get; private set; }

        public double AverageSubject => (double)_subjectChars / _bodyLengths.Count;

        public double BodyMedian => LatencyStats.From([.. _bodyLengths.Select(l => (double)l)]).Median;

        public double BodyP95 => LatencyStats.From([.. _bodyLengths.Select(l => (double)l)]).P95;

        public double BodyMax => _bodyLengths.Max();

        public void Observe(MailMessage message)
        {
            _bodyLengths.Add(message.Body.Length);
            _subjectChars += message.Subject.Length;
            Utf8Bytes += Encoding.UTF8.GetByteCount(message.Subject) + Encoding.UTF8.GetByteCount(message.Sender)
                + Encoding.UTF8.GetByteCount(message.Recipients) + Encoding.UTF8.GetByteCount(message.Body);
        }
    }
}
