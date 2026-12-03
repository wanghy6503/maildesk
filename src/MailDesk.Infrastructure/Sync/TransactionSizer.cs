namespace MailDesk.Infrastructure.Sync;

/// <summary>
/// 以時間決定同步與背景交易的大小：寫入者一次只執行一個交易，大的交易會讓使用者的操作久等，
/// 所以每個交易以約 50 毫秒為目標。第一批 <see cref="FirstBatch"/> 封，之後依上一批的實際時間換算，
/// 限制在 <see cref="MinimumBatch"/> 到 <see cref="MaximumBatch"/> 之間。不是執行緒安全的：每個使用者一個實例。
/// </summary>
public sealed class TransactionSizer
{
    /// <summary>第一批的封數。</summary>
    public const int FirstBatch = 50;

    /// <summary>每批至少的封數。</summary>
    public const int MinimumBatch = 5;

    /// <summary>每批最多的封數。</summary>
    public const int MaximumBatch = 200;

    /// <summary>每個交易的目標時間。</summary>
    public static readonly TimeSpan Target = TimeSpan.FromMilliseconds(50);

    /// <summary>下一批的封數。</summary>
    public int Next { get; private set; } = FirstBatch;

    /// <summary>
    /// 由上一批的封數與實際的時間換算下一批：<c>上一批封數 × 50 毫秒 ÷ 實際的毫秒數</c>，限制在 5 到 200 之間。
    /// 時間是零（計時的解析度不足）時視為非常快，取上限。
    /// </summary>
    /// <param name="previousCount">上一批的封數，至少 1。</param>
    /// <param name="previousElapsed">上一批從交易開始到提交完成的時間。</param>
    public static int Compute(int previousCount, TimeSpan previousElapsed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(previousCount, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(previousElapsed, TimeSpan.Zero);
        if (previousElapsed == TimeSpan.Zero)
        {
            return MaximumBatch;
        }

        double scaled = previousCount * Target.TotalMilliseconds / previousElapsed.TotalMilliseconds;
        return (int)Math.Clamp(Math.Round(scaled), MinimumBatch, MaximumBatch);
    }

    /// <summary>記錄一批的實際時間，更新 <see cref="Next"/>。</summary>
    public void Record(int count, TimeSpan elapsed) => Next = Compute(count, elapsed);
}
