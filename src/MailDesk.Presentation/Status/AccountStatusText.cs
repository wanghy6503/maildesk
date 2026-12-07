using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Status;

/// <summary>帳號節點上狀態圖示的種類；沒有要讓使用者注意的事時不顯示圖示。</summary>
public enum AccountStatusIcon
{
    /// <summary>已連線且沒有待做的工作：不顯示圖示。</summary>
    None,

    /// <summary>正在連線或同步。</summary>
    Syncing,

    /// <summary>離線，等待重試或網路恢復。</summary>
    Offline,

    /// <summary>已停用：不收發郵件。停用是使用者自己的選擇，不是需要處理的問題，所以是中性的圖示。</summary>
    Disabled,

    /// <summary>需要使用者處理才能繼續。</summary>
    NeedsAttention,
}

/// <summary>一個可以執行的帳號動作與它在介面上的文字。</summary>
/// <param name="Action">動作。</param>
/// <param name="Label">按鈕上的文字。</param>
/// <param name="CommandId">
/// 以命令執行時的命令識別字；<see cref="AccountAction.Retry"/> 與 <see cref="AccountAction.SyncNow"/>
/// 直接呼叫同步服務，沒有命令，為 <see langword="null"/>。
/// </param>
public sealed record AccountActionItem(AccountAction Action, string Label, string? CommandId);

/// <summary>把帳號狀態的投影轉成介面上的文字、圖示與動作。純函式。</summary>
public static class AccountStatusText
{
    /// <summary>狀態的說明；投影提供的資源鍵一定要在資源檔中有對應的文字。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔沒有這個狀態的文字。</exception>
    public static string Message(AccountStatusView status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return StatusStrings.Table[status.MessageKey];
    }

    /// <summary>狀態圖示的種類。</summary>
    /// <exception cref="ArgumentOutOfRangeException">狀態不是定義的值。</exception>
    public static AccountStatusIcon Icon(AccountSyncState state) => state switch
    {
        AccountSyncState.Connecting or AccountSyncState.Syncing => AccountStatusIcon.Syncing,
        AccountSyncState.Offline => AccountStatusIcon.Offline,
        AccountSyncState.Disabled => AccountStatusIcon.Disabled,
        AccountSyncState.NeedsSetup
            or AccountSyncState.NeedsReauthorization
            or AccountSyncState.NeedsAttention
            or AccountSyncState.RestoreHeld => AccountStatusIcon.NeedsAttention,
        AccountSyncState.Synced => AccountStatusIcon.None,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "The account state is not a defined value."),
    };

    /// <summary>動作在介面上的文字與執行它的命令。</summary>
    /// <exception cref="ArgumentOutOfRangeException">動作不是定義的值。</exception>
    public static AccountActionItem Item(AccountAction action) => new(
        action,
        StatusStrings.Table["AccountAction_" + action],
        CommandId(action));

    /// <summary>執行動作的命令；直接呼叫同步服務的動作沒有命令。</summary>
    /// <exception cref="ArgumentOutOfRangeException">動作不是定義的值。</exception>
    public static string? CommandId(AccountAction action) => action switch
    {
        AccountAction.Retry or AccountAction.SyncNow => null,
        AccountAction.Enable => CommandIds.AccountEnable,
        AccountAction.Reconfigure => CommandIds.AccountReconfigure,
        AccountAction.SignInAgain => CommandIds.AccountSignInAgain,
        AccountAction.ViewCertificate => CommandIds.AccountViewCertificate,
        AccountAction.ShowHelp => CommandIds.AccountShowHelp,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "The account action is not a defined value."),
    };

    /// <summary>同步工作在狀態列與活動面板上的說明。</summary>
    public static string ActivityDescription(SyncActivity? activity) => activity?.Kind switch
    {
        SyncActivityKind.ListingFolders => StatusStrings.Table["ActivityListingFolders"],
        _ => StatusStrings.Table["ActivitySyncing"],
    };

    /// <summary>同步的進度，0 到 1；無法估計時為 <see langword="null"/>，狀態列只顯示不確定的進度。</summary>
    public static double? Progress(SyncActivity? activity) =>
        activity is { EstimatedTotal: > 0 and var total, Processed: var done }
            ? Math.Clamp(done / (double)total, 0, 1)
            : null;
}
