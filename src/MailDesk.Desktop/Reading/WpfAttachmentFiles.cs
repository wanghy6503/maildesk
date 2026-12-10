using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Presentation.Reading;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace MailDesk.Desktop.Reading;

/// <summary>
/// 附件寫到磁碟與交給系統開啟。寫入前確認完整路徑在目的地資料夾之內，同名時加上編號而不覆寫，
/// 寫完之後加上網際網路區域的來源標記；寫到一半被取消或失敗時不留下檔案。
/// </summary>
/// <remarks>
/// 「開啟」先下載到設定檔目錄的 <c>cache/open/&lt;隨機名稱&gt;/</c> 再以檔案路徑交給系統的預設程式
/// （不經過命令列直譯）；這些檔案在之後的啟動中，超過一天的會被刪除。
/// </remarks>
public sealed partial class WpfAttachmentFiles : IAttachmentFiles
{
    /// <summary>開啟用的暫存檔保留的時間。</summary>
    private static readonly TimeSpan OpenCacheLifetime = TimeSpan.FromDays(1);

    private readonly string _openCache;
    private readonly ILogger<WpfAttachmentFiles> _logger;

    /// <param name="profile">設定檔目錄的配置。</param>
    /// <param name="logger">日誌；只記錄失敗的種類，不記錄檔名或路徑。</param>
    public WpfAttachmentFiles(ProfileLayout profile, ILogger<WpfAttachmentFiles> logger)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(logger);
        _openCache = Path.Combine(profile.Root, "cache", "open");
        _logger = logger;
        PurgeOpenCache();
    }

    /// <inheritdoc/>
    public string? ChooseSaveFile(string suggestedName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(suggestedName);
        var dialog = new SaveFileDialog
        {
            FileName = suggestedName,
            OverwritePrompt = true,
            AddExtension = false,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <inheritdoc/>
    public string? ChooseSaveFolder()
    {
        var dialog = new OpenFolderDialog { Multiselect = false };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    /// <inheritdoc/>
    public string CreateOpenFolder()
    {
        string folder = Path.Combine(_openCache, RandomNumberGenerator.GetHexString(16, lowercase: true));
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <inheritdoc/>
    public async Task<string> WriteAsync(string folder, string fileName, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        Directory.CreateDirectory(folder);
        string unique = AttachmentFileNames.Unique(fileName, candidate => File.Exists(Path.Combine(folder, candidate)));
        string path = Path.GetFullPath(Path.Combine(folder, unique));

        // 淨化過的檔名不含路徑分隔字元，但仍然確認一次：寫入絕不離開目的地資料夾。
        // 磁碟根目錄本身以分隔字元結尾（D:\），不能直接去掉結尾的分隔字元來比較
        if (!string.Equals(
            Path.GetDirectoryName(path),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)),
            StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("The attachment path would leave the destination folder.");
        }

        await WriteToAsync(path, write, cancellationToken).ConfigureAwait(true);
        return path;
    }

    /// <inheritdoc/>
    public async Task WriteToAsync(string path, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(write);
        try
        {
            FileStream file = new(path, FileMode.Create, FileAccess.Write, FileShare.None);
            await using (file.ConfigureAwait(true))
            {
                await write(file, cancellationToken).ConfigureAwait(true);
            }
        }
        catch (Exception exception)
        {
            // 只記錄例外的型別與錯誤碼：例外的訊息可能含有完整路徑。取消是使用者的選擇，不記成錯誤
            if (exception is OperationCanceledException)
            {
                WriteCanceled(_logger);
            }
            else
            {
                WriteFailed(_logger, exception.GetType().Name, exception.HResult);
            }

            Delete(path);
            throw;
        }

        MarkAsFromInternet(path);
    }

    /// <inheritdoc/>
    public bool Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            // 以檔案路徑交給系統的預設程式；UseShellExecute 不經過命令列直譯
            using Process? process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            OpenFailed(_logger, exception.GetType().Name);
            return false;
        }
    }

    /// <summary>加上網際網路區域的來源標記，讓系統與 Office 採取保護措施。</summary>
    private void MarkAsFromInternet(string path)
    {
        try
        {
            File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        }
        catch (IOException exception)
        {
            // 檔案系統不支援替代資料串流（例如 FAT32）；檔案本身已經寫好
            ZoneMarkFailed(_logger, exception.GetType().Name);
        }
        catch (UnauthorizedAccessException exception)
        {
            ZoneMarkFailed(_logger, exception.GetType().Name);
        }
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 刪不掉就留著；下一次寫入會覆寫它
        }
    }

    /// <summary>啟動時刪除超過一天的開啟暫存資料夾。</summary>
    private void PurgeOpenCache()
    {
        if (!Directory.Exists(_openCache))
        {
            return;
        }

        DateTime cutoff = DateTime.UtcNow - OpenCacheLifetime;
        foreach (string folder in Directory.EnumerateDirectories(_openCache))
        {
            try
            {
                if (Directory.GetCreationTimeUtc(folder) < cutoff)
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 檔案還開著就留到下一次啟動
                string reason = exception.GetType().Name;
                OpenCachePurgeFailed(_logger, reason);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Handing an attachment to the system failed ({Reason})")]
    private static partial void OpenFailed(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Writing an attachment to disk failed ({Reason}, HRESULT {HResult:X8}); the partial file was removed")]
    private static partial void WriteFailed(ILogger logger, string reason, int hResult);

    [LoggerMessage(Level = LogLevel.Information, Message = "Writing an attachment to disk was canceled; the partial file was removed")]
    private static partial void WriteCanceled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Marking a saved attachment as coming from the internet failed ({Reason})")]
    private static partial void ZoneMarkFailed(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "An expired folder in the open cache could not be removed ({Reason}); it is retried at the next start")]
    private static partial void OpenCachePurgeFailed(ILogger logger, string reason);
}
