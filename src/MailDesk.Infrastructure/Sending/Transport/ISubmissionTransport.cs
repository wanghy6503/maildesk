using MailDesk.Core.Accounts;
using MailDesk.Core.Sending;

namespace MailDesk.Infrastructure.Sending.Transport;

/// <summary>把一筆已開始提交的寄送交給伺服器，並回傳分類過的結果。</summary>
public interface ISubmissionTransport
{
    /// <summary>
    /// 以 <paramref name="settings"/> 的寄信伺服器與憑證，送出 <paramref name="ticket"/> 的快照與信封。每次使用一條新的連線，完成後登出。
    /// 只使用快照的位元組，不修改它們。
    /// </summary>
    /// <param name="ticket">開始提交時取得的工作單。</param>
    /// <param name="settings">帳號目前的連線設定。</param>
    /// <param name="cancellationToken">
    /// 只用於應用程式結束時中斷連線；被取消時以 <see cref="OperationCanceledException"/> 結束、不回傳結果，
    /// 寄送仍是提交中（下次啟動時成為結果待確認）。
    /// </param>
    /// <returns>分類過的結果；所有連線、協定與未預期的失敗都以結果表達，不擲出例外。</returns>
    Task<SubmissionResult> SubmitAsync(SubmissionTicket ticket, AccountConnectionSettings settings, CancellationToken cancellationToken);
}
