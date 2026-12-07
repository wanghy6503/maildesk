using System.IO;
using System.Security.Cryptography;
using MailDesk.Presentation.Preview;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Preview;

/// <summary>
/// 附件預覽的暫存檔：設定檔目錄的 <c>temp/preview</c> 之下，每次預覽一個隨機名稱的資料夾。建立時（應用程式啟動時）
/// 清除上次遺留的預覽資料夾；<c>temp</c> 中其他功能的檔案（例如備份的暫存資料夾）不在 <c>preview</c> 之下，不會被碰到。
/// </summary>
/// <remarks>可以從任何執行緒呼叫。</remarks>
public sealed partial class PreviewTempFiles : IPreviewFiles
{
    private readonly string _root;
    private readonly ILogger _logger;

    /// <param name="profileRoot">設定檔目錄。</param>
    /// <param name="logger">只記錄失敗的種類，不記錄路徑。</param>
    public PreviewTempFiles(string profileRoot, ILogger<PreviewTempFiles> logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileRoot);
        ArgumentNullException.ThrowIfNull(logger);
        _root = Path.Combine(profileRoot, "temp", "preview");
        _logger = logger;
        PurgeLeftovers();
    }

    /// <summary>預覽暫存資料夾的根目錄。</summary>
    public string Root => _root;

    /// <inheritdoc/>
    public string CreateFolder()
    {
        string folder = Path.Combine(_root, RandomNumberGenerator.GetHexString(16, lowercase: true));
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <inheritdoc/>
    public void Delete(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        string full = Path.GetFullPath(folder);

        // 只刪除預覽自己的資料夾
        if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(_root), StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Only a preview folder can be deleted.", nameof(folder));
        }

        TryDelete(full);
    }

    /// <summary>啟動時刪除上次遺留的預覽資料夾與檔案。</summary>
    private void PurgeLeftovers()
    {
        if (!Directory.Exists(_root))
        {
            return;
        }

        foreach (string folder in Directory.EnumerateDirectories(_root))
        {
            TryDelete(folder);
        }

        foreach (string file in Directory.EnumerateFiles(_root))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                string reason = exception.GetType().Name;
                DeleteFailed(_logger, reason);
            }
        }
    }

    private void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 檔案還開著就留到下一次啟動
            string reason = exception.GetType().Name;
            DeleteFailed(_logger, reason);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "A preview temporary folder could not be removed ({Reason}); it is retried at the next start")]
    private static partial void DeleteFailed(ILogger logger, string reason);
}
