namespace MailDesk.Presentation.Compose;

/// <summary>寄送分割按鈕與寄送命令的動作。</summary>
public enum ComposeSendAction
{
    /// <summary>寄送（依設定的送出前倒數）。</summary>
    Send,

    /// <summary>寄送並封存來源的討論串；只有回覆、全部回覆與轉寄類的草稿提供。</summary>
    SendAndArchive,

    /// <summary>延後寄送：由實作詢問寄送的時間。</summary>
    SendLater,
}

/// <summary>
/// 撰寫檢視的寄送處理：送出前檢查、等待附件、凍結、倒數與延後寄送都由實作負責。容器中沒有實作時，
/// 寄送按鈕與 <c>compose.send</c>、<c>compose.sendLater</c> 不可用並說明原因。
/// </summary>
public interface IComposeSendHandler
{
    /// <summary>
    /// 寄送撰寫檢視中的草稿。呼叫之前撰寫檢視已經把輸入中的收件者轉為標記、並保存了最新的內容（<see cref="ComposeViewModel.SaveNowAsync"/>
    /// 成功）；實作需要再次保存（例如等待附件之後）時可以再呼叫它，鎖定編輯器用 <see cref="ComposeViewModel.SetLocked"/>。
    /// </summary>
    /// <param name="compose">撰寫檢視；<see cref="ComposeViewModel.Draft"/> 是要寄送的草稿。</param>
    /// <param name="action">寄送的動作；<see cref="ComposeSendAction.SendAndArchive"/> 只會在回覆與轉寄類的草稿出現。</param>
    /// <param name="cancellationToken">撰寫檢視關閉時取消。</param>
    /// <returns>草稿已交給寄送時為 <see langword="true"/>，撰寫檢視隨即關閉；使用者取消或檢查沒有通過時為 <see langword="false"/>，撰寫檢視保持開啟。</returns>
    Task<bool> SendAsync(ComposeViewModel compose, ComposeSendAction action, CancellationToken cancellationToken);
}
