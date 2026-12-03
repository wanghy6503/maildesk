namespace MailDesk.Core.Mail;

/// <summary>
/// 郵件識別碼的組成：<c>(s &lt;&lt; 20) | n</c>，<c>s</c> 是收信時間的 Unix 秒，<c>n</c> 是同一秒內的序號。
/// </summary>
/// <remarks>
/// 全文索引以郵件識別碼為 rowid，依 rowid 由新到舊列舉就近似依收信時間由新到舊，搜尋的第一頁可以在取滿時停止。
/// 識別碼只在第一次寫入時產生，之後收信時間被更正也不改變。
/// 一封郵件被清除後，同一秒才第一次被看到的另一封郵件可能拿到相同的識別碼；
/// 介面持有的郵件識別碼只在所屬的討論串仍然存在時有意義。
/// 最大的識別碼是 2⁵³−1，在雙精度浮點數也能精確表示的範圍內。
/// </remarks>
public static class MessageIdLayout
{
    /// <summary>序號的位元數。</summary>
    public const int SequenceBits = 20;

    /// <summary>同一秒內最大的序號。</summary>
    public const long MaxSequence = (1L << SequenceBits) - 1;

    /// <summary>可以表示的最大秒數；更晚的收信時間被夾到這一秒。</summary>
    public const long MaxSecond = (1L << 33) - 1;

    /// <summary>收信時間（Unix 毫秒）所在的秒，負的取 0，過大的取 <see cref="MaxSecond"/>。</summary>
    public static long SecondOf(long unixMilliseconds) =>
        unixMilliseconds < 0 ? 0 : Math.Min(unixMilliseconds / 1000, MaxSecond);

    /// <summary>這一秒的第一個識別碼（序號 0）。</summary>
    public static long FirstIdOf(long second) => second << SequenceBits;

    /// <summary>這一秒的最後一個識別碼（序號 <see cref="MaxSequence"/>）。</summary>
    public static long LastIdOf(long second) => (second << SequenceBits) | MaxSequence;

    /// <summary>識別碼所在的秒。</summary>
    public static long SecondOfId(long id) => id >> SequenceBits;

    /// <summary>識別碼在它那一秒內的序號。</summary>
    public static long SequenceOfId(long id) => id & MaxSequence;

    /// <summary>
    /// 為收信時間產生新的識別碼：同一秒已使用的最大序號加一，沒有時為 0；序號用盡時改用下一秒。
    /// </summary>
    /// <param name="receivedAtUnixMilliseconds">收信時間。</param>
    /// <param name="largestIdInSecond">傳回某一秒中已使用的最大識別碼，沒有時為 <see langword="null"/>。</param>
    /// <exception cref="InvalidOperationException">從那一秒到 <see cref="MaxSecond"/> 的序號全部用盡。</exception>
    public static long Allocate(long receivedAtUnixMilliseconds, Func<long, long?> largestIdInSecond)
    {
        ArgumentNullException.ThrowIfNull(largestIdInSecond);

        for (long second = SecondOf(receivedAtUnixMilliseconds); second <= MaxSecond; second++)
        {
            long? largest = largestIdInSecond(second);
            if (largest is not { } used)
            {
                return FirstIdOf(second);
            }

            if (SequenceOfId(used) < MaxSequence)
            {
                return used + 1;
            }
        }

        throw new InvalidOperationException("No message identifier is left at or after the received time.");
    }
}
