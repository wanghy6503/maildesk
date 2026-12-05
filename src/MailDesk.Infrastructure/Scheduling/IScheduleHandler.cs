using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Scheduling;

/// <summary>
/// 一種排程的擁有者。排程服務在同一個寫入交易中把排程改為已觸發或已錯過、並呼叫這裡的方法，
/// 擁有者在那個交易中完成自己的狀態轉換，所以當機後不會有「排程已觸發、擁有者卻沒有轉換」的情形。
/// 方法在寫入者的執行緒上同步執行，不得等待網路或其他非同步作業；擲出例外時整個交易回復，排程維持等待中。
/// </summary>
public interface IScheduleHandler
{
    /// <summary>這個擁有者處理的排程種類，例如 <c>send</c>；同一種類只能有一個擁有者。</summary>
    string Kind { get; }

    /// <summary>排程在到期時間的容許範圍內被看到：擁有者執行到期的轉換。</summary>
    /// <param name="transaction">把排程改為已觸發的交易。</param>
    /// <param name="ownerId">建立排程時記錄的擁有者識別碼。</param>
    void OnFired(IWriteTransaction transaction, long ownerId);

    /// <summary>排程超過到期時間的容許範圍才被看到（應用程式沒有執行或睡眠）：擁有者把它交給使用者處理，不自動補做。</summary>
    /// <param name="transaction">把排程改為已錯過的交易。</param>
    /// <param name="ownerId">建立排程時記錄的擁有者識別碼。</param>
    void OnMissed(IWriteTransaction transaction, long ownerId);
}
