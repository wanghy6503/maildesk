using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>一組樣本的中位數、p95、最大與最小值（毫秒，取到小數一位）。</summary>
internal sealed record PerfSummary(int Count, double Median, double P95, double Max, double Min)
{
    /// <summary>p95 取最近秩（排序後第 ceil(0.95 n) 個）。</summary>
    public static PerfSummary Of(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return new PerfSummary(0, 0, 0, 0, 0);
        }

        double[] sorted = [.. values.Order()];
        double Rank(double percentile) => sorted[Math.Max(0, (int)Math.Ceiling(percentile * sorted.Length) - 1)];
        return new PerfSummary(
            sorted.Length,
            Math.Round(Rank(0.5), 1),
            Math.Round(Rank(0.95), 1),
            Math.Round(sorted[^1], 1),
            Math.Round(sorted[0], 1));
    }
}

/// <summary>
/// 把量測結果寫進測試輸出與建置輸出的 <c>e2e/perf</c> 目錄（每行一筆 JSON），供報告彙整。
/// 中文保持可讀，不轉成跳脫序列。
/// </summary>
internal static class PerfReport
{
    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>量測環境：作業系統、執行階段、處理器數與記憶體。</summary>
    public static object Environment() => new
    {
        os = RuntimeInformation.OSDescription,
        runtime = RuntimeInformation.FrameworkDescription,
        architecture = RuntimeInformation.ProcessArchitecture.ToString(),
        processors = System.Environment.ProcessorCount,
        machineMemoryGigabytes = Math.Round(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024d / 1024d / 1024d, 1),
        measuredAt = DateTimeOffset.Now,
    };

    public static void Append(string fileName, object record)
    {
        string line = JsonSerializer.Serialize(record, Options);
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        string directory = Path.Combine(BuildOutput.ArtifactsPath, "e2e", "perf");
        Directory.CreateDirectory(directory);
        File.AppendAllText(Path.Combine(directory, fileName), line + System.Environment.NewLine);
    }
}
