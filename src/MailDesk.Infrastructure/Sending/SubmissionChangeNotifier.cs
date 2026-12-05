using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Sending;

/// <summary>
/// 寄送改變的通知。寫入寄送的交易可能屬於別人（排程服務觸發排程、凍結的交易、寄件副本的步驟），
/// 寄送的變動也不在變更集中，所以以「同一個寫入者上的下一個請求」作為提交的界線：
/// 交易中登記之後，排入一個不寫入任何資料的請求，寫入者逐一執行請求，它完成時登記的那個交易一定已經結束，
/// 這時才引發 <see cref="Changed"/>。交易回復時也會引發一次，訂閱者只是多讀一次。
/// 帳號的移除（串聯刪除寄送）與帳號的變更來自變更集，同樣引發。
/// </summary>
/// <remarks>
/// <see cref="Changed"/> 在執行緒集區或寫入者的執行緒上引發，訂閱者必須立即返回，自行轉到介面執行緒並合併。
/// </remarks>
public sealed class SubmissionChangeNotifier : IDisposable
{
    private readonly IStorageWriter _writer;
    private readonly IDisposable _subscription;

    /// <param name="writer">寫入者；交易結束的界線排在它上面。</param>
    /// <param name="changes">變更集的訂閱；有帳號改變的提交引發 <see cref="Changed"/>。</param>
    public SubmissionChangeNotifier(IStorageWriter writer, IChangeSetFeed changes)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(changes);
        _writer = writer;
        _subscription = changes.Subscribe(OnChanged);
    }

    /// <summary>寄送可能改變：寫入寄送的交易已經結束，或帳號被移除、改變。</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// 在寫入寄送的交易中呼叫：這個交易結束之後引發一次 <see cref="Changed"/>；同一個交易中多次呼叫只引發一次。
    /// 只排入請求，不等待，所以可以在寫入者的執行緒上呼叫。
    /// </summary>
    public void NotifyAfter(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        Notification notification = transaction.State<Notification>();
        if (notification.Requested)
        {
            return;
        }

        notification.Requested = true;

        // 寫入者正在關閉時請求以例外結束，仍然引發：之後不會再有寫入，多一次讀取沒有害處
        _ = _writer
            .ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, static _ => { }, CancellationToken.None)
            .ContinueWith(
                static (completed, state) =>
                {
                    _ = completed.Exception;
                    ((SubmissionChangeNotifier)state!).Raise();
                },
                this,
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
    }

    public void Dispose() => _subscription.Dispose();

    private void OnChanged(ChangeSet changes)
    {
        if (changes.Accounts.Count > 0)
        {
            Raise();
        }
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>一個交易是否已經排入界線。</summary>
    private sealed class Notification
    {
        public bool Requested { get; set; }
    }
}
