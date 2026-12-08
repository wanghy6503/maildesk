namespace MailDesk.Core.Updates;

/// <summary>
/// 更新流程實際的動作，由封裝框架實作。<see cref="UpdateService"/> 只負責狀態與順序，
/// 因此狀態的轉換可以在沒有安裝、沒有網路的情況下測試。
/// </summary>
public interface IUpdateBackend
{
    /// <summary>這份應用程式是由安裝程式或可攜版安裝的，而且知道要去哪裡檢查更新。</summary>
    bool IsAvailable { get; }

    /// <summary>目前執行中的版本。</summary>
    string CurrentVersion { get; }

    /// <summary>
    /// 詢問有沒有新版本。
    /// </summary>
    /// <returns>新版本的版本號；已經是最新版時為 <see langword="null"/>。</returns>
    Task<string?> CheckAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 下載上一次 <see cref="CheckAsync"/> 找到的版本。
    /// </summary>
    /// <param name="progress">下載的百分比（0 到 100）。</param>
    /// <param name="cancellationToken">應用程式結束時取消。</param>
    Task DownloadAsync(IProgress<int> progress, CancellationToken cancellationToken);

    /// <summary>
    /// 安排已下載的更新在這個程序結束之後套用並重新啟動。這個方法自己不結束程序：
    /// 呼叫端接著走應用程式共同的結束流程，草稿與背景工作才有機會收尾。
    /// </summary>
    void ApplyAfterExit();
}
