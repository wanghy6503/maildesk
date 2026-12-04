using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Operations;

namespace MailDesk.Infrastructure.Sync;

/// <summary>一個郵件操作遇到錯誤時的處理方式。</summary>
public enum OperationFailureAction
{
    /// <summary>
    /// 不計入操作的失敗：意圖維持等待中（送出中的維持送出中，下次先核對），帳號依它自己的規則離線與重試。
    /// 網路、伺服器暫時無法服務、連線數上限、驗證與政策類的錯誤都是這一類。
    /// </summary>
    LeavePending,

    /// <summary>依退避重試，次數用完之後操作失敗。</summary>
    RetryWithBackoff,

    /// <summary>換一條新連線立即重試一次，之後操作失敗。</summary>
    RetryOnNewConnection,

    /// <summary>操作失敗，交給使用者重試或放棄。</summary>
    Fail,
}

/// <summary>一個錯誤的處理方式、要記錄的失敗，以及是否要排定重新列出資料夾。</summary>
/// <param name="Action">處理方式。</param>
/// <param name="Failure">
/// 寫入操作日誌的失敗。<see cref="OperationFailureAction.LeavePending"/> 不計入操作的失敗，所以不寫入操作（寫入會增加嘗試次數），
/// 只出現在診斷日誌與帳號的狀態中。
/// </param>
/// <param name="ListFolders">資料夾在伺服器上已不存在，要重新列出資料夾。</param>
public sealed record OperationFailureDecision(OperationFailureAction Action, OperationFailure Failure, bool ListFolders = false);

/// <summary>
/// 郵件操作遇到的錯誤到處理方式的對應。與同步步驟的失敗政策分開：同步的目標是最終讀到正確的資料，一個資料夾退避就好；
/// 操作帶著使用者的意圖，不能無聲地放棄，所以重試用完之後要變成需要使用者處理的失敗。
/// </summary>
public static class OperationFailurePolicy
{
    /// <summary>伺服器錯誤依退避重試的次數。</summary>
    public const int ServerFailureRetries = 3;

    /// <summary>協定錯誤換一條新連線重試的次數。</summary>
    public const int ProtocolRetries = 1;

    /// <summary>決定一個命令的失敗怎麼處理。</summary>
    /// <param name="error">分類過的錯誤。</param>
    /// <param name="attempts">這個操作已經嘗試過的次數（這一次還沒計入）。</param>
    public static OperationFailureDecision Decide(MailError error, int attempts)
    {
        ArgumentNullException.ThrowIfNull(error);
        OperationFailure failure = OperationFailure.Of(error);
        switch (error.Reason)
        {
            case MailErrorReason.Unreachable:
            case MailErrorReason.ConnectionLost:
            case MailErrorReason.TimedOut:
            case MailErrorReason.ServerUnavailable:
            case MailErrorReason.TooManyConnections:
            case MailErrorReason.CredentialRejected:
            case MailErrorReason.AuthorizationRevoked:
            case MailErrorReason.AuthorizationDenied:
            case MailErrorReason.SecretUndecryptable:
            case MailErrorReason.SecretMissing:
            case MailErrorReason.ClientRegistrationInvalid:
            case MailErrorReason.CertificateUntrusted:
            case MailErrorReason.ProtocolDisabled:
            case MailErrorReason.AppPasswordRequired:
            case MailErrorReason.ScopeNotGranted:
                return new OperationFailureDecision(OperationFailureAction.LeavePending, failure);

            // 資料夾不存在：來源、目的地或標籤已經不在伺服器上；重新列出資料夾讓本機跟上
            case MailErrorReason.FolderMissing:
                return new OperationFailureDecision(OperationFailureAction.Fail, failure, ListFolders: true);

            // 沒有權限或資料夾唯讀：再試幾次也一樣
            case MailErrorReason.AccessBlocked:
                return new OperationFailureDecision(
                    OperationFailureAction.Fail,
                    OperationFailure.Of(error.Category, OperationReasons.FolderReadOnly, error.Diagnostic));

            case MailErrorReason.ServerFailure when ImapErrorClassifier.HasResponseCode(error, "OVERQUOTA"):
                return new OperationFailureDecision(
                    OperationFailureAction.Fail,
                    OperationFailure.Of(error.Category, OperationReasons.OverQuota, error.Diagnostic));

            case MailErrorReason.UnexpectedResponse:
            case MailErrorReason.CommandRejected:
                return new OperationFailureDecision(
                    attempts < ProtocolRetries ? OperationFailureAction.RetryOnNewConnection : OperationFailureAction.Fail,
                    failure);

            default:
                return new OperationFailureDecision(
                    attempts < ServerFailureRetries ? OperationFailureAction.RetryWithBackoff : OperationFailureAction.Fail,
                    failure);
        }
    }

    /// <summary>伺服器沒有安全完成這個操作所需的擴充（沒有 MOVE 也沒有 UIDPLUS，或永久刪除沒有 UIDPLUS）。</summary>
    public static OperationFailureDecision NotSupported(string diagnostic) =>
        new(OperationFailureAction.Fail, OperationFailure.Of(MailErrorCategory.Protocol, OperationReasons.NotSupported, diagnostic));

    /// <summary>資料夾的 UIDVALIDITY 不等於操作記錄的世代，而且還沒有送出任何命令。</summary>
    public static OperationFailureDecision FolderRecreated { get; } =
        new(OperationFailureAction.Fail, OperationFailure.Of(MailErrorCategory.Data, OperationReasons.FolderRecreated));

    /// <summary>命令的結果不明，而且資料夾已被重建，無法核對。</summary>
    public static OperationFailureDecision UnknownResultAfterFolderRecreated { get; } =
        new(OperationFailureAction.Fail, OperationFailure.Of(MailErrorCategory.Data, OperationReasons.UnknownResultAfterFolderRecreated));
}
