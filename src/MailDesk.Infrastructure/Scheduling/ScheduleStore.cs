using MailDesk.Core.Scheduling;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Scheduling;

/// <summary>
/// 本機排程的寫入：在呼叫端的寫入交易中建立、取消與變更排程，或由非同步版本自己開一個交易。
/// 每個寫入了排程的交易引發一次 <see cref="Written"/>，排程服務據此在交易結束後重新評估，呼叫端不必另外通知。
/// </summary>
/// <remarks>
/// 排程只有等待中會改變：取消與變更時間都以「狀態仍是等待中」為條件，與排程服務的觸發在寫入者上依序執行，
/// 所以觸發與取消同時發生時只有一個成功，從傳回的列數可以知道是哪一個。
/// </remarks>
public sealed class ScheduleStore
{
    private readonly IStorageWriter _writer;
    private readonly TimeProvider _time;

    /// <param name="writer">非同步版本使用的寫入者。</param>
    /// <param name="timeProvider">排程的建立時間。</param>
    public ScheduleStore(IStorageWriter writer, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _writer = writer;
        _time = timeProvider;
    }

    /// <summary>
    /// 一個交易寫入了排程。在那個交易之中、寫入者的執行緒上引發，同一個交易只引發一次。
    /// 交易這時還沒有提交（之後也可能回復），所以訂閱者只能排入寫入者上的請求（它們一定在這個交易結束之後才執行）並立即返回，
    /// 不得讀取資料庫或等待。
    /// </summary>
    public event EventHandler? Written;

    /// <summary>在呼叫端的寫入交易中建立一個等待中的排程。</summary>
    /// <param name="transaction">呼叫端的寫入交易；它回復時排程也不存在。</param>
    /// <param name="kind">種類；必須有登錄的處理常式，否則到期時只記錄錯誤、維持等待中。</param>
    /// <param name="ownerId">擁有者的識別碼，到期時原樣交給處理常式。</param>
    /// <param name="dueAt">
    /// 到期時間，以毫秒保存。已經過去的時間也接受：交易結束後立即被評估，過去超過容許範圍（60 秒）時是已錯過。
    /// </param>
    /// <returns>排程的識別碼。</returns>
    /// <exception cref="ArgumentException"><paramref name="kind"/> 是空字串。</exception>
    public long Create(IWriteTransaction transaction, string kind, long ownerId, DateTimeOffset dueAt)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrEmpty(kind);
        long id = transaction.Int64(
            $"INSERT INTO schedule (kind, owner_id, due_at, state, created_at) VALUES (@kind, @owner, @due, '{ScheduleSql.Pending}', @now) RETURNING id",
            ("@kind", kind),
            ("@owner", ownerId),
            ("@due", dueAt.ToUnixTimeMilliseconds()),
            ("@now", _time.GetUtcNow().ToUnixTimeMilliseconds()));
        Notify(transaction);
        return id;
    }

    /// <summary>在呼叫端的寫入交易中取消某個擁有者所有等待中的排程（同一種類）。</summary>
    /// <returns>
    /// 取消的排程數。0 表示沒有等待中的排程：可能已經觸發或錯過（處理常式已在那個交易中執行），或從來沒有建立。
    /// </returns>
    public int Cancel(IWriteTransaction transaction, string kind, long ownerId)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrEmpty(kind);
        int cancelled = transaction.Execute(
            $"UPDATE schedule SET state = '{ScheduleSql.Cancelled}' WHERE kind = @kind AND owner_id = @owner AND state = '{ScheduleSql.Pending}'",
            ("@kind", kind),
            ("@owner", ownerId));
        if (cancelled > 0)
        {
            Notify(transaction);
        }

        return cancelled;
    }

    /// <summary>在呼叫端的寫入交易中變更某個擁有者所有等待中的排程（同一種類）的到期時間。</summary>
    /// <param name="transaction">呼叫端的寫入交易。</param>
    /// <param name="kind">種類。</param>
    /// <param name="ownerId">擁有者的識別碼。</param>
    /// <param name="dueAt">新的到期時間；與 <see cref="Create"/> 相同，過去的時間會被立即評估。</param>
    /// <returns>變更的排程數；0 表示沒有等待中的排程（已經觸發、錯過或取消）。</returns>
    public int Reschedule(IWriteTransaction transaction, string kind, long ownerId, DateTimeOffset dueAt)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrEmpty(kind);
        int changed = transaction.Execute(
            $"UPDATE schedule SET due_at = @due WHERE kind = @kind AND owner_id = @owner AND state = '{ScheduleSql.Pending}'",
            ("@kind", kind),
            ("@owner", ownerId),
            ("@due", dueAt.ToUnixTimeMilliseconds()));
        if (changed > 0)
        {
            Notify(transaction);
        }

        return changed;
    }

    /// <summary>以自己的寫入交易執行 <see cref="Create"/>；交易開始之前取消時不建立。</summary>
    public Task<long> CreateAsync(string kind, long ownerId, DateTimeOffset dueAt, CancellationToken cancellationToken) =>
        WriteAsync(transaction => Create(transaction, kind, ownerId, dueAt), cancellationToken);

    /// <summary>以自己的寫入交易執行 <see cref="Cancel"/>；交易開始之前取消時不取消排程。</summary>
    public Task<int> CancelAsync(string kind, long ownerId, CancellationToken cancellationToken) =>
        WriteAsync(transaction => Cancel(transaction, kind, ownerId), cancellationToken);

    /// <summary>以自己的寫入交易執行 <see cref="Reschedule"/>；交易開始之前取消時不變更。</summary>
    public Task<int> RescheduleAsync(string kind, long ownerId, DateTimeOffset dueAt, CancellationToken cancellationToken) =>
        WriteAsync(transaction => Reschedule(transaction, kind, ownerId, dueAt), cancellationToken);

    private Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work, CancellationToken cancellationToken) =>
        _writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, work, cancellationToken);

    private void Notify(IWriteTransaction transaction)
    {
        WriteMark mark = transaction.State<WriteMark>();
        if (mark.Raised)
        {
            return;
        }

        mark.Raised = true;
        Written?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>一個交易是否已經引發過 <see cref="Written"/>。</summary>
    private sealed class WriteMark
    {
        public bool Raised { get; set; }
    }
}

/// <summary>排程狀態在資料庫中的名稱與它們的轉換。</summary>
internal static class ScheduleSql
{
    public const string Pending = "pending";
    public const string Fired = "fired";
    public const string Missed = "missed";
    public const string Cancelled = "cancelled";

    public static ScheduleState Parse(string state) => state switch
    {
        Pending => ScheduleState.Pending,
        Fired => ScheduleState.Fired,
        Missed => ScheduleState.Missed,
        Cancelled => ScheduleState.Cancelled,
        _ => throw new InvalidOperationException($"Unknown schedule state '{state}'."),
    };
}
