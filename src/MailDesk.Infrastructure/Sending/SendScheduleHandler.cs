using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Sending;

/// <summary>
/// 寄送排程（送出前倒數與延後寄送）的擁有者：排程觸發時排程中的寄送改為待送出，錯過時改為需要處理（排程已錯過）。
/// 轉換在排程服務把排程改為已觸發或已錯過的同一個交易中完成。寄送已不存在或不再是排程中時不做任何事、不擲出例外，
/// 所以排程服務的交易照常提交，排程不會一直停在等待中。
/// </summary>
public sealed class SendScheduleHandler : IScheduleHandler
{
    /// <summary>寄送排程的種類；排程的擁有者識別碼是寄送的識別碼。</summary>
    public const string ScheduleKind = "send";

    private readonly SubmissionStore _store;

    /// <param name="store">寄送的狀態機。</param>
    public SendScheduleHandler(SubmissionStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    public string Kind => ScheduleKind;

    public void OnFired(IWriteTransaction transaction, long ownerId) => _store.ScheduleDue(transaction, new SubmissionId(ownerId));

    public void OnMissed(IWriteTransaction transaction, long ownerId) => _store.ScheduleMissed(transaction, new SubmissionId(ownerId));
}
