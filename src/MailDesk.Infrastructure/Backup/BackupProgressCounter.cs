namespace MailDesk.Infrastructure.Backup;

/// <summary>
/// 累計處理的位元組數，並在進度有明顯變化時才回報：每次緩衝區的複製都回報會讓介面執行緒被大量的通知淹沒。
/// 約每百分之一（至少每 256 KB）回報一次，完成時一定回報。不是執行緒安全的。
/// </summary>
internal sealed class BackupProgressCounter(long total, Action<long, long>? report)
{
    private const long MinimumStep = 256 * 1024;

    private readonly long _step = Math.Max(total / 100, MinimumStep);
    private long _done;
    private long _reported = -1;

    public long Done => _done;

    /// <summary>加上剛處理的位元組數。</summary>
    public void Add(long bytes)
    {
        _done += bytes;
        if (report is null || (_done - _reported < _step && _done < total))
        {
            return;
        }

        _reported = _done;
        report(_done, total);
    }

    /// <summary>設定累計的位元組數（呼叫端自己累計時使用）。</summary>
    public void Set(long done) => Add(done - _done);
}
