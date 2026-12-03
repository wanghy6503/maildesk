using System.Globalization;
using MailDesk.Infrastructure.Profiles;
using MailDesk.SyntheticMail;

namespace MailDesk.PerfLab.Scenarios;

/// <summary>
/// 產品儲存的寫入量：以合成資料產生器經由寫入者、郵件儲存與內容檔案區寫入完整的設定檔，
/// 與歷史同步相同的路徑（每個交易 50 封、背景優先級、提交前重算）。產生的設定檔留給讀取模型的情境使用。
/// </summary>
internal static class SyntheticWriteScenario
{
    public static void Run(LabContext context, ReportSection section)
    {
        section.Note("Each size is a fresh profile written by MailDesk.SyntheticMail through StorageWriter with the product transaction participants (MailStore, then SearchIndex) + ContentStore: "
            + "3 accounts (one using labels), 50 messages per transaction, background priority, full-text index maintained in the same transactions.");
        section.Note("A transaction is timed from ExecuteAsync to completion: per copy WriteMessage + UpsertPlacement, labels, body part content references, snippet, then the MailStore recompute and the full-text index rows before commit.");
        section.Note("Body files for the next batch are written to the content store (one fsync per file, in parallel) while the current transaction runs; total time includes both and ends when the writer has closed the database.");

        ReportTable table = section.Table("Synthetic profile write throughput", "Messages", "Copies", "Threads", "Transactions", "Total s", "Messages/s",
            "Tx median ms", "Tx p95 ms", "Tx max ms", "Content files", "Content MB", "Content write s (overlapped)", "Database MB");
        foreach (int size in context.Options.Sizes)
        {
            LabContext.Progress($"  {size}: generating a synthetic profile");
            SyntheticMailResult result = SyntheticProfiles.Generate(context, size);
            LatencyStats stats = LatencyStats.From(result.TransactionMilliseconds);
            table.Add(result.Messages, result.Placements, result.Threads, stats.Count, result.Elapsed.TotalSeconds, result.Messages / result.Elapsed.TotalSeconds,
                stats.Median, stats.P95, stats.Max, result.ContentFiles, result.ContentBytes / 1024d / 1024d, result.ContentElapsed.TotalSeconds,
                new FileInfo(result.Profile.DatabaseFile).Length / 1024d / 1024d);
        }
    }
}

/// <summary>PerfLab 工作目錄中各規模的合成設定檔；同一次執行中只產生一次。</summary>
internal static class SyntheticProfiles
{
    public static string PathOf(LabContext context, int size) =>
        Path.Combine(context.WorkDirectory, string.Create(CultureInfo.InvariantCulture, $"synthetic-{size}"));

    public static SyntheticMailResult Generate(LabContext context, int size) =>
        SyntheticMailGenerator.GenerateAsync(new SyntheticMailOptions
        {
            ProfileDirectory = PathOf(context, size),
            MessageCount = size,
            Seed = context.Options.Seed,
            Overwrite = true,
        }).GetAwaiter().GetResult();

    /// <summary>取得設定檔目錄；寫入量的情境沒有執行過時先產生。</summary>
    public static string Ensure(LabContext context, int size)
    {
        string path = PathOf(context, size);
        if (!File.Exists(ProfileLayout.Resolve(path).DatabaseFile))
        {
            LabContext.Progress($"  {size}: generating a synthetic profile");
            Generate(context, size);
        }

        return path;
    }
}
