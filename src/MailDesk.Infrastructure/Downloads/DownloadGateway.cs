using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Sync;

namespace MailDesk.Infrastructure.Downloads;

/// <summary>下載工作可以在連線上做的事：以唯讀方式開啟資料夾，與以 <c>BODY.PEEK</c> 分段下載。</summary>
public interface IDownloadSession
{
    /// <summary>以唯讀方式（EXAMINE）開啟資料夾。</summary>
    /// <param name="folderPath">資料夾在伺服器上的完整名稱。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>資料夾目前的 UIDVALIDITY；與副本記錄的世代不同時，副本的 UID 已經不指向同一封郵件。</returns>
    /// <exception cref="MailErrorException">失敗；資料夾不存在時是 <see cref="MailErrorReason.FolderMissing"/>。</exception>
    Task<uint> ExamineAsync(string folderPath, CancellationToken cancellationToken);

    /// <summary>
    /// 把開啟的資料夾中一封郵件的一個部分（或完整原始內容）以 1 MB 的區段寫入 <paramref name="destination"/>；
    /// 寫入的是伺服器傳回的原始位元組，尚未解除傳輸編碼。
    /// </summary>
    /// <param name="uid">郵件的 UID。</param>
    /// <param name="section">部分編號；空字串表示完整原始內容。</param>
    /// <param name="destination">寫入的串流；失敗或取消時可能已有部分資料，由呼叫端捨棄。</param>
    /// <param name="progress">每段寫入後回報這個部分累計的位元組數。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">失敗；郵件已不存在時是 <see cref="MailErrorReason.MessageMissing"/>。</exception>
    Task DownloadAsync(uint uid, string section, Stream destination, IProgress<long>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// 在帳號的下載連線上執行下載工作的入口。同步執行者是唯一使用帳號連線的元件，所以下載都經由它，不自行建立連線。
/// </summary>
public interface IDownloadGateway
{
    /// <summary>
    /// 依優先級排隊，在帳號的下載連線上執行 <paramref name="work"/>：互動優先於預抓，同一優先級依排入的順序。
    /// 呼叫時就排入佇列（不在第一個等待之後），所以依序呼叫的工作依序排隊。
    /// </summary>
    /// <param name="account">帳號。</param>
    /// <param name="priority">優先級。</param>
    /// <param name="work">下載工作；傳入的連線不屬於工作，工作結束後不再使用它。</param>
    /// <param name="cancellationToken">取消；開始之前取消時不執行，進行中取消會中斷該連線的命令。</param>
    /// <returns>工作的結果；工作的例外原樣交給呼叫端。</returns>
    /// <exception cref="MailErrorException">無法建立連線（離線等）。</exception>
    /// <exception cref="DownloadUnavailableException">帳號的同步執行者沒有在執行，或在工作完成之前停止了。</exception>
    Task<T> RunAsync<T>(AccountId account, DownloadPriority priority, Func<IDownloadSession, CancellationToken, Task<T>> work, CancellationToken cancellationToken);
}

/// <summary>帳號的同步執行者沒有在執行（停用、移除、尚未啟動或正在停止），所以這次不下載。</summary>
public sealed class DownloadUnavailableException : Exception
{
    public DownloadUnavailableException()
        : base("The account has no running sync actor.")
    {
    }

    public DownloadUnavailableException(string message)
        : base(message)
    {
    }

    public DownloadUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>以 IMAP 配接器的工作階段實作的下載連線。</summary>
/// <param name="session">下載連線；不屬於這個物件，不釋放它。</param>
public sealed class ImapDownloadSession(ImapSession session) : IDownloadSession
{
    public async Task<uint> ExamineAsync(string folderPath, CancellationToken cancellationToken) =>
        (await session.ExamineAsync(folderPath, cancellationToken)).UidValidity;

    public Task DownloadAsync(uint uid, string section, Stream destination, IProgress<long>? progress, CancellationToken cancellationToken) =>
        session.DownloadAsync(uid, section, destination, progress, cancellationToken);
}

/// <summary>以監督者的 <see cref="MailSyncSupervisor.RunDownloadAsync"/> 實作的下載入口。</summary>
/// <param name="supervisor">同步的監督者。</param>
public sealed class SupervisorDownloadGateway(MailSyncSupervisor supervisor) : IDownloadGateway
{
    public async Task<T> RunAsync<T>(AccountId account, DownloadPriority priority, Func<IDownloadSession, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        Task<T> running;
        try
        {
            running = supervisor.RunDownloadAsync(account, priority, (session, token) => work(new ImapDownloadSession(session), token), cancellationToken);
        }
        catch (InvalidOperationException exception)
        {
            // 沒有執行者，或執行者的下載佇列已經停止（ObjectDisposedException 也屬於這一類）
            throw new DownloadUnavailableException("The account has no running sync actor.", exception);
        }

        try
        {
            return await running;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // 呼叫端沒有取消：執行者停止時排隊中與進行中的工作以取消結束
            throw new DownloadUnavailableException("The sync actor stopped before the download finished.", exception);
        }
    }
}
