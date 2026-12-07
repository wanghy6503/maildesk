namespace MailDesk.Infrastructure.LocalArchive;

/// <summary>讀取一個 EML 檔的結果。</summary>
public enum MessageFileReadOutcome
{
    /// <summary>完整讀入了。</summary>
    Read,

    /// <summary>檔案或它所在的資料夾不存在。</summary>
    NotFound,

    /// <summary>檔案超過 <see cref="MessageFileParser.MaxSize"/>，沒有讀取內容。</summary>
    TooLarge,

    /// <summary>無法讀取（沒有權限、被其他程式鎖住、讀取途中檔案變短等）。</summary>
    Unreadable,
}

/// <summary>讀取一個 EML 檔的結果與內容。</summary>
/// <param name="Outcome">結果。</param>
/// <param name="Content">完整的內容；沒有讀入時是空的。</param>
public readonly record struct MessageFileRead(MessageFileReadOutcome Outcome, ReadOnlyMemory<byte> Content);

/// <summary>
/// 以唯讀方式把 EML 檔完整讀入記憶體，讀完立即關閉檔案；超過大小上限的檔案不讀取內容。
/// 開啟檔案時允許其他程式同時讀取，也允許它被刪除或改名。
/// </summary>
public static class MessageFileReader
{
    /// <summary>讀取檔案；失敗以結果回報，不擲出例外（取消除外）。</summary>
    /// <param name="path">檔案的絕對路徑。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="OperationCanceledException">被取消。</exception>
    public static async Task<MessageFileRead> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete,
                bufferSize: 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > MessageFileParser.MaxSize)
            {
                return new MessageFileRead(MessageFileReadOutcome.TooLarge, default);
            }

            byte[] content = new byte[stream.Length];
            await stream.ReadExactlyAsync(content, cancellationToken).ConfigureAwait(false);
            return new MessageFileRead(MessageFileReadOutcome.Read, content);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new MessageFileRead(MessageFileReadOutcome.NotFound, default);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return new MessageFileRead(MessageFileReadOutcome.Unreadable, default);
        }
    }
}
