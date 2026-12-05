namespace MailDesk.Core.Scheduling;

/// <summary>本機排程的狀態。只有等待中會改變；其他三個是結束的狀態。</summary>
public enum ScheduleState
{
    /// <summary>還沒有到期，或已到期而正在等排程服務處理。</summary>
    Pending,

    /// <summary>在到期時間的容許範圍內被處理，擁有者已執行到期的轉換。</summary>
    Fired,

    /// <summary>超過到期時間的容許範圍才被看到（應用程式沒有執行或電腦睡眠），擁有者已把它交給使用者處理，不會自動補做。</summary>
    Missed,

    /// <summary>擁有者在到期之前取消。</summary>
    Cancelled,
}

/// <summary>一個本機排程。</summary>
/// <param name="Id">排程的識別碼。</param>
/// <param name="Kind">種類，例如寄送的 <c>send</c>；決定擁有者識別碼指向什麼。</param>
/// <param name="OwnerId">擁有者的識別碼，例如寄送的識別碼。</param>
/// <param name="DueAt">到期時間。</param>
/// <param name="State">狀態。</param>
/// <param name="CreatedAt">建立的時間。</param>
/// <param name="FiredAt">已觸發或已錯過時，排程服務處理它的時間；其他狀態為 <see langword="null"/>。</param>
public sealed record ScheduleEntry(
    long Id,
    string Kind,
    long OwnerId,
    DateTimeOffset DueAt,
    ScheduleState State,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FiredAt);

/// <summary>讀取某個擁有者的排程，供介面顯示倒數或預定的時間。</summary>
public interface IScheduleReader
{
    /// <summary>
    /// 某個擁有者的所有排程，依建立的順序（最後一個是最近建立的）。已觸發、已錯過與已取消的排程保留一段時間後會被刪除，
    /// 所以結束的排程不一定還在。擁有者不存在或沒有排程時傳回空的清單。
    /// </summary>
    /// <param name="kind">排程的種類。</param>
    /// <param name="ownerId">擁有者的識別碼。</param>
    /// <param name="cancellationToken">取消讀取。</param>
    Task<IReadOnlyList<ScheduleEntry>> ListAsync(string kind, long ownerId, CancellationToken cancellationToken);
}

/// <summary>本機排程服務的事件通知。</summary>
public interface ILocalScheduler
{
    /// <summary>
    /// 時間可能已經越過某個到期時間而計時器沒有察覺：系統從睡眠恢復、系統時間被改變時呼叫。
    /// 服務在背景立即重新評估所有等待中的排程（到期的觸發或標為已錯過，再為下一個到期的設定計時器）。
    /// 只排入工作、立即返回，可以在介面執行緒上呼叫；服務還沒有啟動或已經停止時不做任何事。
    /// </summary>
    void Reevaluate();
}
