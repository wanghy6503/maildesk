namespace MailDesk.Core.Compose.Identities;

/// <summary>
/// 寄件身分的唯讀查詢：撰寫檢視的寄件者選擇器、「我的位址」與命令的可用性都從這裡取得身分。
/// 身分的新增、修改與刪除不在這個介面。
/// </summary>
public interface IIdentityDirectory
{
    /// <summary>
    /// 所有啟用中帳號的寄件身分：先依帳號的排序，同一個帳號內再依身分的排序（帳號身分不一定在最前面）。
    /// 停用中的帳號不能寄送，它的身分不列出。沒有任何帳號時是空的清單。
    /// </summary>
    /// <param name="cancellationToken">取消讀取；取消時擲出 <see cref="OperationCanceledException"/>。</param>
    Task<IReadOnlyList<SendingIdentity>> ListAsync(CancellationToken cancellationToken = default);
}
