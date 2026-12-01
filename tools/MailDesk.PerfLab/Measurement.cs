using System.Diagnostics;

namespace MailDesk.PerfLab;

/// <summary>一組延遲樣本（毫秒）的摘要統計。</summary>
internal sealed record LatencyStats(int Count, double Median, double P95, double Max)
{
    public static LatencyStats From(IReadOnlyCollection<double> samples)
    {
        if (samples.Count == 0)
        {
            return new LatencyStats(0, double.NaN, double.NaN, double.NaN);
        }

        double[] sorted = [.. samples.Order()];
        return new LatencyStats(sorted.Length, Percentile(sorted, 0.50), Percentile(sorted, 0.95), sorted[^1]);
    }

    private static double Percentile(double[] sorted, double fraction)
    {
        // 最近秩法：不做內插，樣本少時 p95 會等於最大值，這是刻意保守的讀法
        int rank = (int)Math.Ceiling(fraction * sorted.Length);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
    }
}

internal static class Measure
{
    public static double Milliseconds(Action action)
    {
        long start = Stopwatch.GetTimestamp();
        action();
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    /// <summary>
    /// 先暖身再重複量測：至少 <paramref name="minRepetitions"/> 次，之後在時間預算用完或達到上限時停止，
    /// 讓便宜的查詢取得足夠樣本、昂貴的查詢不拖垮整體執行時間。
    /// </summary>
    public static LatencyStats Repeat(Action action, int warmups, int minRepetitions, int maxRepetitions, TimeSpan budget)
    {
        for (int i = 0; i < warmups; i++)
        {
            action();
        }

        var samples = new List<double>(maxRepetitions);
        long start = Stopwatch.GetTimestamp();
        while (samples.Count < maxRepetitions
            && (samples.Count < minRepetitions || Stopwatch.GetElapsedTime(start) < budget))
        {
            samples.Add(Milliseconds(action));
        }

        return LatencyStats.From(samples);
    }
}
