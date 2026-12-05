using MailDesk.Core.Compose;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Sending;

/// <summary>
/// 寄送的狀態轉換在同一個寫入交易中對草稿做的事。由草稿儲存實作；寄送儲存在凍結、返回草稿與提交成功的交易中呼叫，
/// 所以寄送與草稿的狀態永遠一致：已提交的草稿恰好被一筆未結束的寄送參照。
/// </summary>
public interface IDraftSubmissionParticipant
{
    /// <summary>凍結：草稿改為已提交，刪除它的本機草稿郵件（是討論串最後一封時連同討論串）；內容、附件與伺服器副本保留。</summary>
    /// <exception cref="InvalidOperationException">草稿不存在或不是編輯中。</exception>
    void MarkSubmitted(IWriteTransaction transaction, DraftId draft);

    /// <summary>返回草稿：已提交的草稿回到編輯中，重新建立本機草稿郵件。</summary>
    /// <exception cref="InvalidOperationException">草稿不存在或不是已提交。</exception>
    void ReturnToEditing(IWriteTransaction transaction, DraftId draft);

    /// <summary>
    /// 提交成功：刪除草稿與它的附件記錄。草稿有伺服器副本時，改為一份立即可以刪除伺服器副本的已捨棄墓碑，
    /// 由草稿同步刪除伺服器上的副本後再刪除。草稿已不存在時不做任何事。
    /// </summary>
    void CompleteSent(IWriteTransaction transaction, DraftId draft);
}
