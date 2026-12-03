using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;

namespace MailDesk.Infrastructure.Sync;

/// <summary>失敗發生的位置。</summary>
public enum FailureScope
{
    /// <summary>帳號層級：建立連線、驗證、列出資料夾。</summary>
    Account,

    /// <summary>某個資料夾的步驟（STATUS、開啟、抓取、搜尋），而連線仍然可用。</summary>
    Folder,
}

/// <summary>同步執行者對一個錯誤的處理。</summary>
public enum FailureHandling
{
    /// <summary>帳號離線，依帳號的退避重試（網路類錯誤、伺服器暫時無法服務、連線數上限）。資料夾層級遇到時升級為帳號層級。</summary>
    Backoff,

    /// <summary>憑證被拒：依 <see cref="CredentialRetryPolicy"/> 重試，用完之後需要重新授權。</summary>
    CredentialRetry,

    /// <summary>帳號需要設定，不重試。</summary>
    NeedsSetup,

    /// <summary>帳號需要重新授權，不重試。</summary>
    NeedsReauthorization,

    /// <summary>帳號需要處理，不自動重試。</summary>
    NeedsAttention,

    /// <summary>
    /// 依帳號的退避公式重試，最多 <see cref="SyncFailurePolicy.ServerFailureRetries"/> 次；仍失敗時帳號層級需要處理、資料夾層級該資料夾退避。
    /// </summary>
    RetryWithBackoff,

    /// <summary>換一條新連線立即重試 1 次；仍失敗時帳號層級需要處理、資料夾層級該資料夾退避。</summary>
    RetryOnNewConnection,

    /// <summary>該資料夾在這一輪中略過，之後依資料夾的退避再試；帳號狀態不變。</summary>
    FolderBackoff,
}

/// <summary>錯誤的類別與原因到處理方式與帳號狀態的對應。</summary>
public static class SyncFailurePolicy
{
    /// <summary>伺服器錯誤依退避重試的次數。</summary>
    public const int ServerFailureRetries = 3;

    /// <summary>決定錯誤的處理方式。</summary>
    /// <param name="error">分類過的錯誤。</param>
    /// <param name="scope">錯誤發生的位置。</param>
    public static FailureHandling Classify(MailError error, FailureScope scope)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Reason switch
        {
            MailErrorReason.Unreachable or MailErrorReason.ConnectionLost or MailErrorReason.TimedOut => FailureHandling.Backoff,
            MailErrorReason.ServerUnavailable or MailErrorReason.TooManyConnections => FailureHandling.Backoff,
            MailErrorReason.ServerFailure => FailureHandling.RetryWithBackoff,
            MailErrorReason.UnexpectedResponse or MailErrorReason.CommandRejected => FailureHandling.RetryOnNewConnection,

            // 連線仍可用時資料夾層級的其他錯誤（資料夾不存在、沒有權限等）只影響該資料夾
            _ when scope == FailureScope.Folder => FailureHandling.FolderBackoff,
            MailErrorReason.CredentialRejected => FailureHandling.CredentialRetry,
            MailErrorReason.AuthorizationRevoked or MailErrorReason.SecretUndecryptable => FailureHandling.NeedsReauthorization,
            MailErrorReason.SecretMissing or MailErrorReason.ClientRegistrationInvalid => FailureHandling.NeedsSetup,
            MailErrorReason.CertificateUntrusted => FailureHandling.NeedsAttention,
            MailErrorReason.ProtocolDisabled
                or MailErrorReason.AccessBlocked
                or MailErrorReason.AuthorizationDenied
                or MailErrorReason.AppPasswordRequired
                or MailErrorReason.ScopeNotGranted => FailureHandling.NeedsAttention,

            // 帳號層級不該出現資料類的錯誤；出現時當成伺服器的錯誤，重試後交給使用者
            _ => FailureHandling.RetryWithBackoff,
        };
    }

    /// <summary>
    /// 不再自動重試時帳號進入的狀態；<see cref="FailureHandling.Backoff"/> 與重試中的錯誤是 <see cref="AccountSyncState.Offline"/>。
    /// </summary>
    /// <param name="handling">處理方式。</param>
    /// <param name="retriesExhausted">重試已經用完（<see cref="FailureHandling.CredentialRetry"/>、<see cref="FailureHandling.RetryWithBackoff"/>、<see cref="FailureHandling.RetryOnNewConnection"/>）。</param>
    public static AccountSyncState AccountStateFor(FailureHandling handling, bool retriesExhausted) => handling switch
    {
        FailureHandling.NeedsSetup => AccountSyncState.NeedsSetup,
        FailureHandling.NeedsReauthorization => AccountSyncState.NeedsReauthorization,
        FailureHandling.NeedsAttention => AccountSyncState.NeedsAttention,
        FailureHandling.CredentialRetry => retriesExhausted ? AccountSyncState.NeedsReauthorization : AccountSyncState.Offline,
        FailureHandling.RetryWithBackoff or FailureHandling.RetryOnNewConnection =>
            retriesExhausted ? AccountSyncState.NeedsAttention : AccountSyncState.Offline,
        FailureHandling.Backoff => AccountSyncState.Offline,
        _ => throw new ArgumentOutOfRangeException(nameof(handling), handling, "A folder backoff does not change the account state."),
    };
}
