using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;

namespace MailDesk.Core.Accounts;

/// <summary>使用者對帳號可以執行的動作；介面依它呈現按鈕或命令。</summary>
public enum AccountAction
{
    /// <summary>啟用帳號（<see cref="IAccountUseCases.SetEnabledAsync"/>）。</summary>
    Enable,

    /// <summary>重新設定帳號的連線設定。</summary>
    Reconfigure,

    /// <summary>重新登入：重新輸入密碼或重新完成 OAuth（<see cref="IAccountUseCases.ReauthorizeWithPasswordAsync"/>、<see cref="IAccountUseCases.ReauthorizeWithOAuthAsync"/>）。</summary>
    SignInAgain,

    /// <summary>檢視不受信任的憑證，決定是否放行（<see cref="IAccountUseCases.TrustCertificateAsync"/>）。</summary>
    ViewCertificate,

    /// <summary>查看說明：供應者或組織的設定要由使用者在供應者那邊處理。</summary>
    ShowHelp,

    /// <summary>立即重試（<see cref="IMailSyncService.Retry"/>）。</summary>
    Retry,

    /// <summary>立即同步（<see cref="IMailSyncService.SyncNow"/>）。</summary>
    SyncNow,
}

/// <summary>帳號狀態的投影：發生了什麼、使用者可以做什麼，以及呈現它需要的資料。文字由介面的資源檔依 <see cref="MessageKey"/> 提供。</summary>
public sealed record AccountStatusView
{
    public required AccountId Account { get; init; }

    public required AccountSyncState State { get; init; }

    /// <summary>
    /// 說明的資源鍵：<c>AccountStatus_</c> 加上狀態，需要依原因說明時再加上 <c>_</c> 與原因的名稱
    /// （例如 <c>AccountStatus_NeedsAttention_CertificateUntrusted</c>）。
    /// </summary>
    public required string MessageKey { get; init; }

    /// <summary>可以執行的動作，依建議的順序；沒有時是空的。</summary>
    public required IReadOnlyList<AccountAction> Actions { get; init; }

    /// <summary>造成目前狀態的錯誤的原因；沒有時為 <see langword="null"/>。供說明的細節與診斷使用。</summary>
    public MailErrorReason? Reason { get; init; }

    /// <summary>錯誤的診斷代碼（回應碼、OAuth 的錯誤代碼），供「詳細資料」呈現；不含位址或機密。</summary>
    public string? Diagnostic { get; init; }

    /// <summary><see cref="AccountAction.ViewCertificate"/> 要呈現的憑證；其他時候為 <see langword="null"/>。</summary>
    public ServerCertificateInfo? Certificate { get; init; }

    /// <summary>離線時下一次自動重試的時間；等待網路恢復時為 <see langword="null"/>。</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }

    /// <summary>同步中的步驟與進度。</summary>
    public SyncActivity? Activity { get; init; }

    /// <summary>最近一次完成完整一輪的時間。</summary>
    public DateTimeOffset? LastFullRoundCompletedAt { get; init; }

    /// <summary>正在退避、無法同步的資料夾；帳號狀態不因它們改變。</summary>
    public IReadOnlyList<FolderId> FailingFolders { get; init; } = [];
}

/// <summary>把同步執行者發布的帳號狀態轉成介面可以直接呈現的投影。純函式。</summary>
public static class AccountStatusProjection
{
    private const string Prefix = "AccountStatus_";

    private static readonly AccountAction[] None = [];

    /// <summary>投影一個狀態快照。</summary>
    /// <exception cref="ArgumentOutOfRangeException">狀態不是定義的值。</exception>
    public static AccountStatusView Project(AccountSyncStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        MailError? error = status.Error;
        (string detail, AccountAction[] actions) = status.State switch
        {
            AccountSyncState.Disabled => (string.Empty, [AccountAction.Enable]),
            AccountSyncState.NeedsSetup => (NeedsSetupDetail(error), [AccountAction.Reconfigure]),
            AccountSyncState.NeedsReauthorization => (NeedsReauthorizationDetail(error), [AccountAction.SignInAgain]),
            AccountSyncState.NeedsAttention => NeedsAttention(error),
            AccountSyncState.Connecting or AccountSyncState.Syncing => (string.Empty, None),
            AccountSyncState.Synced => (string.Empty, [AccountAction.SyncNow]),
            AccountSyncState.Offline => (OfflineDetail(error, status.NextAttemptAt), [AccountAction.Retry]),

            // 還原後的暫停只能在還原核對中解除，帳號本身沒有可以執行的動作
            AccountSyncState.RestoreHeld => (string.Empty, None),
            _ => throw new ArgumentOutOfRangeException(nameof(status), status.State, "The account state is not a defined value."),
        };

        return new AccountStatusView
        {
            Account = status.Account,
            State = status.State,
            MessageKey = Prefix + status.State + (detail.Length == 0 ? string.Empty : "_" + detail),
            Actions = actions,
            Reason = error?.Reason,
            Diagnostic = error?.Diagnostic,
            Certificate = actions.Contains(AccountAction.ViewCertificate) ? error?.Certificate : null,
            NextAttemptAt = status.State == AccountSyncState.Offline ? status.NextAttemptAt : null,
            Activity = status.State == AccountSyncState.Syncing ? status.Activity : null,
            LastFullRoundCompletedAt = status.LastFullRoundCompletedAt,
            FailingFolders = status.FailingFolders,
        };
    }

    /// <summary>連線設定無法使用時執行者不附錯誤；機密不存在與用戶端登錄無效各有說明。</summary>
    private static string NeedsSetupDetail(MailError? error) => error?.Reason switch
    {
        null => "SettingsUnusable",
        MailErrorReason.SecretMissing or MailErrorReason.ClientRegistrationInvalid => error.Reason.ToString(),
        _ => string.Empty,
    };

    private static string NeedsReauthorizationDetail(MailError? error) => error?.Reason switch
    {
        MailErrorReason.CredentialRejected or MailErrorReason.AuthorizationRevoked or MailErrorReason.SecretUndecryptable => error.Reason.ToString(),
        _ => string.Empty,
    };

    /// <summary>
    /// 需要處理：憑證不受信任時檢視憑證；供應者或組織的政策先查看說明，修正之後重試。需要應用程式密碼或未授予範圍時，
    /// 修正的方式是以新的密碼或重新同意登入，所以改為重新登入。伺服器與協定錯誤超過重試上限時只能重試。
    /// </summary>
    private static (string Detail, AccountAction[] Actions) NeedsAttention(MailError? error) => error?.Reason switch
    {
        MailErrorReason.CertificateUntrusted => (error.Reason.ToString(), [AccountAction.ViewCertificate]),
        MailErrorReason.AppPasswordRequired or MailErrorReason.ScopeNotGranted =>
            (error.Reason.ToString(), [AccountAction.ShowHelp, AccountAction.SignInAgain]),
        MailErrorReason.ProtocolDisabled or MailErrorReason.AccessBlocked or MailErrorReason.AuthorizationDenied =>
            (error.Reason.ToString(), [AccountAction.ShowHelp, AccountAction.Retry]),
        _ => (string.Empty, [AccountAction.Retry]),
    };

    /// <summary>
    /// 離線：沒有錯誤也沒有重試時間是等待網路恢復；網路類錯誤合併為連線失敗；伺服器暫時無法服務、連線數上限與重試中的
    /// 密碼被拒各有說明；其他重試中的錯誤用一般的說明。
    /// </summary>
    private static string OfflineDetail(MailError? error, DateTimeOffset? nextAttemptAt) => error switch
    {
        null => nextAttemptAt is null ? "NoNetwork" : string.Empty,
        { Category: MailErrorCategory.Network } => "ConnectionFailed",
        { Reason: MailErrorReason.ServerUnavailable or MailErrorReason.TooManyConnections or MailErrorReason.CredentialRejected } => error.Reason.ToString(),
        _ => string.Empty,
    };
}
