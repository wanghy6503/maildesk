namespace MailDesk.Infrastructure.Sync;

/// <summary>同步的等待時間：帳號的退避、資料夾的退避與監督者重新啟動執行者的間隔。</summary>
public static class SyncBackoff
{
    /// <summary>帳號退避的第一個等待時間。</summary>
    public static readonly TimeSpan AccountBase = TimeSpan.FromSeconds(5);

    /// <summary>帳號退避的上限。</summary>
    public static readonly TimeSpan AccountCeiling = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan[] FolderSchedule =
    [
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(2),
        TimeSpan.FromHours(6),
    ];

    private static readonly TimeSpan[] RestartSchedule =
    [
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(30),
    ];

    /// <summary>
    /// 第 <paramref name="failures"/> 次連續失敗後的等待時間：<c>min(5 分鐘, 5 秒 × 2^(n−1))</c> 乘上 0.5 到 1 之間的亂數。
    /// 亂數讓同時失敗的帳號不會同時重試。
    /// </summary>
    /// <param name="failures">連續失敗的次數，至少 1。</param>
    /// <param name="random">0 以上、小於 1 的亂數。</param>
    public static TimeSpan Account(int failures, double random)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failures, 1);
        if (random is < 0 or >= 1 || double.IsNaN(random))
        {
            throw new ArgumentOutOfRangeException(nameof(random), "The random factor is in [0, 1).");
        }

        // 2^6 × 5 秒已超過上限，指數不必再大，也避免溢位
        double seconds = AccountBase.TotalSeconds * Math.Pow(2, Math.Min(failures - 1, 16));
        TimeSpan delay = TimeSpan.FromSeconds(Math.Min(seconds, AccountCeiling.TotalSeconds));
        return delay * (0.5 + (0.5 * random));
    }

    /// <summary>
    /// 資料夾第 <paramref name="failures"/> 次連續失敗後，到下一次嘗試的時間：5 分鐘、30 分鐘、2 小時，之後每 6 小時。
    /// </summary>
    /// <param name="failures">連續失敗的次數，至少 1。</param>
    public static TimeSpan Folder(int failures)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failures, 1);
        return FolderSchedule[Math.Min(failures, FolderSchedule.Length) - 1];
    }

    /// <summary>
    /// 同步執行者第 <paramref name="crashes"/> 次連續擲出未預期的例外之後，監督者重新啟動它之前等待的時間：
    /// 1 分鐘、5 分鐘、30 分鐘，之後每 30 分鐘。
    /// </summary>
    /// <param name="crashes">連續的次數，至少 1。</param>
    public static TimeSpan Restart(int crashes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(crashes, 1);
        return RestartSchedule[Math.Min(crashes, RestartSchedule.Length) - 1];
    }
}
