using System.Globalization;
using MailDesk.PerfLab.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.PerfLab.Scenarios;

/// <summary>
/// 每個查詢 × 每種做法：在新的唯讀連線上量第一次執行（SQLite 頁快取為空；作業系統檔案快取通常已熱），
/// 再於同一連線重複量測。結果與產生資料時算好的正確答案比對，記錄漏找與多找的筆數。
/// </summary>
internal static class QueryLatencyScenario
{
    public static void Run(LabContext context, ReportSection section)
    {
        section.Note("Cold = first execution on a new read-only connection (SQLite page cache empty, OS file cache warm). Warm = later executions on that connection.");
        section.Note("Warm repetitions: at least 5 (3 when the cold run exceeds 100 ms, 2 when it exceeds 300 ms outside --full), more until a time budget per cell is used; n shows the count. p95 uses nearest rank, so with few samples it equals the maximum.");
        section.Note("Scans are only run for queries of one or two characters, the case they exist for; the non-CJK trigram is not run for queries containing CJK characters, which it cannot contain. '-' marks skipped cells.");
        section.Note("Expected = messages whose subject, sender, recipients or body contain the query as an exact case-insensitive substring, without any normalisation.");
        section.Note("Routed = unigram phrase for queries containing CJK or of at most two characters, non-CJK trigram for the rest.");

        foreach (int size in context.Options.Sizes)
        {
            Dataset dataset = context.Dataset(size);
            LabContext.Progress($"  {size}: queries");
            List<SearchStrategy> strategies =
            [
                SearchStrategy.Routed, SearchStrategy.UnigramPhrase, SearchStrategy.LatinTrigramMatch, SearchStrategy.ScanAll, SearchStrategy.ScanNarrow,
            ];
            if (dataset.HasTrigram)
            {
                strategies.InsertRange(0, [SearchStrategy.TrigramMatch, SearchStrategy.TrigramLike]);
            }

            if (dataset.HasTrigramDetailNone)
            {
                strategies.Add(SearchStrategy.TrigramNoneLike);
            }

            ReportTable detail = section.Table(Invariant($"{size:N0} messages: every query and strategy"), "Query", "Kind", "Strategy", "Expected", "Returned",
                "Missing", "Extra", "Cold ms", "Median ms", "p95 ms", "Max ms", "n");
            ReportTable pivot = section.Table(Invariant($"{size:N0} messages: warm median ms (result check)"),
                ["Query", "Expected", .. strategies.Select(s => s.Name)]);

            foreach (SearchQuery query in dataset.Truth.Queries)
            {
                bool shortQuery = query.Text.Length <= 2;
                List<object?> pivotRow = [query.Text, dataset.Truth.All[query.Text].Count];
                foreach (SearchStrategy strategy in strategies)
                {
                    bool isScan = strategy == SearchStrategy.ScanAll || strategy == SearchStrategy.ScanNarrow;
                    bool pointless = strategy == SearchStrategy.LatinTrigramMatch && SearchSchema.ContainsCjk(query.Text);
                    if ((isScan && !shortQuery) || pointless)
                    {
                        pivotRow.Add("-");
                        continue;
                    }

                    HashSet<long> expected = strategy.Scoped ? dataset.Truth.Narrow[query.Text] : dataset.Truth.All[query.Text];
                    Cell cell = Measure(dataset.Path, strategy, query.Text, context.Options.Full);
                    int missing = expected.Count(id => !cell.Ids.Contains(id));
                    int extra = cell.Ids.Count(id => !expected.Contains(id));
                    detail.Add(query.Text, query.Kind, strategy.Name, expected.Count, cell.Ids.Count, missing, extra,
                        cell.ColdMs, cell.Warm.Median, cell.Warm.P95, cell.Warm.Max, cell.Warm.Count);
                    string check = cell.Error is not null ? "error"
                        : missing == 0 && extra == 0 ? "ok"
                        : cell.Ids.Count == 0 ? "no rows"
                        : Invariant($"-{missing}/+{extra}");
                    pivotRow.Add(cell.Error is not null ? "error" : Invariant($"{Round(cell.Warm.Median)} ({check})"));
                }

                pivot.Add([.. pivotRow]);
            }
        }
    }

    private static Cell Measure(string path, SearchStrategy strategy, string query, bool full)
    {
        using SqliteConnection connection = Db.OpenReader(path);
        try
        {
            using SqliteCommand command = strategy.Prepare(connection, query);
            HashSet<long> ids = [];
            double cold = PerfLab.Measure.Milliseconds(() => ids = [.. Db.Ids(command)]);
            // 慢的查詢（全表掃描）以第一次執行代替暖身，重複次數也減少，否則預設執行超過時間預算
            bool slow = cold > 100;
            bool verySlow = cold > 300 && !full;
            LatencyStats warm = PerfLab.Measure.Repeat(() => Db.Ids(command),
                warmups: slow ? 0 : 1,
                minRepetitions: verySlow ? 2 : slow ? 3 : 5,
                maxRepetitions: full ? 100 : 30,
                budget: TimeSpan.FromMilliseconds(full ? 2000 : 300));
            return new Cell(ids, cold, warm, null);
        }
        catch (SqliteException e)
        {
            return new Cell([], double.NaN, LatencyStats.From([]), e.Message);
        }
    }

    private static string Round(double ms) => ms.ToString(ms < 10 ? "0.00" : ms < 100 ? "0.0" : "0", CultureInfo.InvariantCulture);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private sealed record Cell(HashSet<long> Ids, double ColdMs, LatencyStats Warm, string? Error);
}
