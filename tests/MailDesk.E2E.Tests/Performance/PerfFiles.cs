namespace MailDesk.E2E.Tests.Performance;

/// <summary>量測留下的暫存目錄的清理。</summary>
internal static class PerfFiles
{
    /// <summary>刪除整個目錄；行程剛結束時系統可能還鎖著它開啟的檔案，短暫重試。</summary>
    public static void Delete(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 10)
                {
                    return;
                }

                Thread.Sleep(300);
            }
        }
    }
}
