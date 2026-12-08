using System.Reflection;
using MailDesk.Core.Updates;
using Velopack;
using Velopack.Locators;

namespace MailDesk.Desktop.Updates;

/// <summary>
/// 以封裝框架實作的更新動作。
/// </summary>
/// <remarks>
/// <para>
/// 檢查只送出一個取得版本清單的請求，帶著架構與作業系統；安裝過的應用程式另外帶產品名稱與目前的版本
/// （所有安裝都相同，不是識別碼）。沒有使用者、裝置或安裝的識別碼，也沒有 Cookie；分批推送因此不會啟用。
/// </para>
/// <para>
/// 更新來源未設定，或這份應用程式不是安裝過的（開發建置）時，<see cref="IsAvailable"/> 為
/// <see langword="false"/>，所有動作都不做任何事，也不建立任何連線。
/// </para>
/// </remarks>
public sealed class VelopackUpdateBackend : IUpdateBackend
{
    private readonly UpdateManager? _manager;
    private readonly string _currentVersion;
    private UpdateInfo? _found;

    /// <param name="feedUrl">更新來源；未設定時更新功能關閉。</param>
    /// <param name="locator">安裝位置的來源；測試傳入自己的位置。<see langword="null"/> 時使用目前程序的位置。</param>
    /// <param name="currentVersion">目前的版本；<see langword="null"/> 時取自安裝資訊或組件。</param>
    public VelopackUpdateBackend(string? feedUrl, IVelopackLocator? locator = null, string? currentVersion = null)
    {
        _manager = string.IsNullOrWhiteSpace(feedUrl) ? null : Create(feedUrl, locator);
        _currentVersion = currentVersion
            ?? _manager?.CurrentVersion?.ToString()
            ?? typeof(VelopackUpdateBackend).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? "unknown";
    }

    public bool IsAvailable => _manager is { IsInstalled: true };

    public string CurrentVersion => _currentVersion;

    public async Task<string?> CheckAsync(CancellationToken cancellationToken)
    {
        if (_manager is not { IsInstalled: true } manager)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        UpdateInfo? info = await manager.CheckForUpdatesAsync().ConfigureAwait(false);
        _found = info;
        return info?.TargetFullRelease.Version.ToString();
    }

    public async Task DownloadAsync(IProgress<int> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (_manager is not { IsInstalled: true } manager || _found is not { } info)
        {
            return;
        }

        await manager.DownloadUpdatesAsync(info, progress.Report, cancellationToken).ConfigureAwait(false);
    }

    public void ApplyAfterExit()
    {
        if (_manager is not { IsInstalled: true } manager || _found is not { } info)
        {
            return;
        }

        // 不顯示框架自己的進度視窗，套用完成後重新啟動；這個呼叫只是交代工作，結束由應用程式自己的流程完成
        manager.WaitExitThenApplyUpdates(info.TargetFullRelease, silent: true, restart: true, restartArgs: []);
    }

    private static UpdateManager Create(string feedUrl, IVelopackLocator? locator) =>
        locator is null ? new UpdateManager(feedUrl) : new UpdateManager(feedUrl, new UpdateOptions(), locator);
}
