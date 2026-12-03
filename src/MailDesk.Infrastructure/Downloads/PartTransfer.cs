using System.IO.Pipelines;
using MailDesk.Core.Content;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage.Content;

namespace MailDesk.Infrastructure.Downloads;

/// <summary>
/// 把一個部分從下載連線經傳輸編碼的解碼串接到內容檔案區：兩者以管線相連、同時進行，不把整個部分放在記憶體中。
/// 內容檔案區先寫入唯一的暫存檔、完成後才改名，失敗或取消時刪除暫存檔，所以不會留下不完整的內容檔案。
/// </summary>
internal static class PartTransfer
{
    // 管線中最多暫存的未讀資料；下載以 1 MB 為一段，超過時暫停寫入直到解碼的一端讀走
    private const long PauseWriterThreshold = 2L * 1024 * 1024;
    private const long ResumeWriterThreshold = 1L * 1024 * 1024;

    /// <summary>下載並寫入內容檔案區。</summary>
    /// <param name="session">已開啟資料夾的下載連線。</param>
    /// <param name="uid">郵件的 UID。</param>
    /// <param name="section">部分編號；空字串表示完整原始內容。</param>
    /// <param name="transferEncoding">部分的傳輸編碼；完整原始內容為 <see langword="null"/>（不解碼）。</param>
    /// <param name="content">內容檔案區。</param>
    /// <param name="progress">這個部分累計從伺服器收到的位元組數。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>寫入的內容（解碼後的雜湊與位元組數）。</returns>
    public static async Task<StoredContent> DownloadAsync(
        IDownloadSession session,
        uint uid,
        string section,
        string? transferEncoding,
        ContentStore content,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: PauseWriterThreshold, resumeWriterThreshold: ResumeWriterThreshold, useSynchronizationContext: false));
        Task produce = ProduceAsync(session, uid, section, pipe.Writer, progress, abort.Token);
        Task<StoredContent> consume = ConsumeAsync(pipe.Reader, transferEncoding, content, abort, abort.Token);
        // 兩端都結束才返回，所以返回時暫存檔一定已經改名或刪除。兩端都失敗時（下載失敗，解碼的一端讀到同一個例外），
        // 等待傳回的是排在前面的下載的例外，例如郵件不存在
        await Task.WhenAll(produce, consume);
        return await consume;
    }

    private static async Task ProduceAsync(IDownloadSession session, uint uid, string section, PipeWriter writer, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        try
        {
            await using (Stream destination = writer.AsStream(leaveOpen: true))
            {
                await session.DownloadAsync(uid, section, destination, progress, cancellationToken);
            }

            await writer.CompleteAsync();
        }
        catch (Exception exception)
        {
            await writer.CompleteAsync(exception);
            throw;
        }
    }

    private static async Task<StoredContent> ConsumeAsync(PipeReader reader, string? transferEncoding, ContentStore content, CancellationTokenSource abort, CancellationToken cancellationToken)
    {
        try
        {
            await using Stream decoded = TransferDecoding.Open(reader.AsStream(), transferEncoding);
            return await content.WriteAsync(decoded, cancellationToken);
        }
        catch
        {
            // 寫入失敗（例如磁碟已滿）時不必再下載剩下的區段
            await abort.CancelAsync();
            throw;
        }
    }
}

/// <summary>把一個部分的累計位元組數轉成整次下載的進度。</summary>
internal sealed class TransferProgress(IProgress<ContentDownloadProgress>? target, long? estimatedTotal) : IProgress<long>
{
    private long _completedParts;
    private long _current;

    /// <summary>從頭開始（換一份副本重新下載）。</summary>
    public void Restart()
    {
        _completedParts = 0;
        _current = 0;
    }

    /// <summary>開始下一個部分：已完成的部分計入基數。</summary>
    public void NextPart()
    {
        _completedParts += _current;
        _current = 0;
    }

    public void Report(long value)
    {
        _current = value;
        target?.Report(new ContentDownloadProgress(_completedParts + value, estimatedTotal));
    }
}
