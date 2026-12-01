using MailDesk.PerfLab.Corpus;
using MailDesk.PerfLab.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.PerfLab.Scenarios;

/// <summary>
/// 單封郵件的新增、修改內文、刪除，各自一個交易（含提交），在已建好索引的資料庫上量測。
/// 每種索引組合處理自己新增的郵件，結束時索引與資料仍一致。
/// </summary>
internal static class IncrementalUpdateScenario
{
    private static readonly (string Name, SearchIndexes Indexes)[] Configurations =
    [
        ("base tables only", SearchIndexes.None),
        ("base + unigram", SearchIndexes.Unigram),
        ("base + unigram + non-CJK trigram", SearchIndexes.Unigram | SearchIndexes.LatinTrigram),
        ("base + trigram", SearchIndexes.Trigram),
        ("base + trigram + unigram", SearchIndexes.Trigram | SearchIndexes.Unigram),
    ];

    public static void Run(LabContext context, ReportSection section)
    {
        int operations = context.Options.Full ? 300 : 100;
        section.Note($"{operations} operations of each kind per configuration; each operation is BEGIN IMMEDIATE ... COMMIT on the writer connection (WAL, synchronous=NORMAL).");
        section.Note("Update replaces the body: trigram needs the old text to delete its entries (read back from message_text); unigram rewrites the whole row.");

        foreach (int size in context.Options.Sizes)
        {
            Dataset dataset = context.Dataset(size);
            LabContext.Progress($"  {size}: incremental updates");
            ReportTable table = section.Table($"{size:N0} messages: milliseconds per single-message transaction", "Configuration", "Operation",
                "Median ms", "p95 ms", "Max ms", "n");
            using SqliteConnection connection = Db.OpenWriter(dataset.Path);
            foreach ((string name, SearchIndexes indexes) in Configurations.Where(c => dataset.HasTrigram || !c.Indexes.HasFlag(SearchIndexes.Trigram)))
            {
                using var writer = new MessageWriter(connection, indexes);
                MailMessage[] messages = [.. Enumerable.Range(0, operations).Select(_ => dataset.NewMessage())];
                MailMessage[] replacements = [.. Enumerable.Range(0, operations).Select(_ => dataset.NewMessage())];

                AddRow(table, name, "insert", messages.Select(m => Timed(writer, () => writer.Insert(m))));
                AddRow(table, name, "update body", messages.Select((m, i) => Timed(writer, () => writer.UpdateBody(m.Id, replacements[i].Body))));
                AddRow(table, name, "delete", messages.Select(m => Timed(writer, () => writer.Delete(m.Id))));
            }
        }
    }

    private static double Timed(MessageWriter writer, Action operation) => Measure.Milliseconds(() =>
    {
        writer.Begin();
        operation();
        writer.Commit();
    });

    private static void AddRow(ReportTable table, string configuration, string operation, IEnumerable<double> samples)
    {
        LatencyStats stats = LatencyStats.From([.. samples]);
        table.Add(configuration, operation, stats.Median, stats.P95, stats.Max, stats.Count);
    }
}
