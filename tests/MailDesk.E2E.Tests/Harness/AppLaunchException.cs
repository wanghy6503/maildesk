namespace MailDesk.E2E.Tests.Harness;

/// <summary>
/// 應用程式沒有在時限內出現主視窗。丟出前測試工具已結束該行程並刪除設定檔目錄，
/// 這裡保留行程識別碼與目錄，讓測試可以確認確實沒有殘留。
/// </summary>
internal sealed class AppLaunchException(string message, int processId, string profileDirectory) : Exception(message)
{
    public int ProcessId { get; } = processId;

    public string ProfileDirectory { get; } = profileDirectory;
}
