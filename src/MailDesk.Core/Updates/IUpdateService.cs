namespace MailDesk.Core.Updates;

/// <summary>更新流程目前所在的階段。</summary>
public enum UpdateState
{
    /// <summary>還沒有檢查過，或上一次檢查的結果已經不再顯示。</summary>
    Idle,

    /// <summary>正在向更新來源詢問版本清單。</summary>
    Checking,

    /// <summary>已經是最新版本。</summary>
    UpToDate,

    /// <summary>有新版本可以下載。</summary>
    UpdateAvailable,

    /// <summary>正在下載新版本。</summary>
    Downloading,

    /// <summary>新版本已經下載完成，重新啟動後套用。</summary>
    ReadyToApply,

    /// <summary>檢查或下載失敗；原因只記在日誌，介面只說明失敗。</summary>
    Failed,
}

/// <summary>
/// 更新流程的目前狀態。
/// </summary>
/// <param name="State">所在的階段。</param>
/// <param name="AvailableVersion">可以更新到的版本；沒有新版本時為 <see langword="null"/>。</param>
/// <param name="DownloadPercent">下載的百分比（0 到 100）；不在下載中時為 0。</param>
/// <param name="LastCheckedAt">最後一次檢查完成的時間；還沒有檢查過時為 <see langword="null"/>。</param>
public sealed record UpdateStatus(
    UpdateState State,
    string? AvailableVersion,
    int DownloadPercent,
    DateTimeOffset? LastCheckedAt)
{
    /// <summary>還沒有檢查過的初始狀態。</summary>
    public static UpdateStatus Initial { get; } = new(UpdateState.Idle, null, 0, null);
}

/// <summary>
/// 應用程式的更新：檢查、下載，以及在下次啟動時套用。
/// </summary>
/// <remarks>
/// <para>
/// 更新來源在建置時指定。沒有指定（開發建置），或這份應用程式不是由安裝程式或可攜版安裝的，
/// <see cref="IsAvailable"/> 為 <see langword="false"/>：這時介面不顯示任何更新相關的項目，也不會對外連線。
/// </para>
/// <para>
/// 檢查只取得版本清單，不送出使用者、裝置或安裝的識別碼，也不使用 Cookie。
/// 下載與重新啟動都由使用者按下，不會在背景自行完成。
/// </para>
/// <para>除了 <see cref="StatusChanged"/> 之外的成員只能在介面執行緒上使用。</para>
/// </remarks>
public interface IUpdateService
{
    /// <summary>狀態改變時引發；可能在背景執行緒上引發，訂閱者自行轉到介面執行緒。</summary>
    event EventHandler? StatusChanged;

    /// <summary>這份應用程式能不能檢查更新（已安裝而且建置時指定了更新來源）。</summary>
    bool IsAvailable { get; }

    /// <summary>目前執行中的版本。</summary>
    string CurrentVersion { get; }

    /// <summary>目前的狀態。</summary>
    UpdateStatus Status { get; }

    /// <summary>
    /// 向更新來源詢問有沒有新版本。<see cref="IsAvailable"/> 為 <see langword="false"/> 時不做任何事。
    /// 失敗時狀態轉為 <see cref="UpdateState.Failed"/>，不擲出例外。
    /// </summary>
    Task CheckAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 下載 <see cref="UpdateState.UpdateAvailable"/> 時找到的版本。不在那個狀態時不做任何事。
    /// 失敗時狀態轉為 <see cref="UpdateState.Failed"/>，不擲出例外。
    /// </summary>
    Task DownloadAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 安排已下載的更新在這個程序結束之後套用，並重新啟動。
    /// 不在 <see cref="UpdateState.ReadyToApply"/> 時不做任何事並傳回 <see langword="false"/>。
    /// </summary>
    /// <returns>已經安排並開始結束流程時為 <see langword="true"/>。</returns>
    bool ApplyAndRestart();
}
