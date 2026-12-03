namespace MailDesk.Infrastructure.Storage;

/// <summary>移轉無法進行的原因。</summary>
public enum StorageMigrationFailure
{
    /// <summary>資料庫的版本比這個應用程式支援的新，由較新的版本寫入過。</summary>
    NewerVersion,

    /// <summary>移轉前的備份失敗，例如磁碟空間不足；沒有套用任何移轉。</summary>
    BackupFailed,

    /// <summary>套用移轉時失敗；所有移轉已回復，資料庫維持原本的版本。</summary>
    MigrationFailed,
}

/// <summary>
/// 郵件資料庫無法移轉到這個應用程式支援的版本。資料庫沒有被修改；
/// 應用程式不能以這個資料庫啟動，啟動流程據此以結束代碼 1 結束。
/// </summary>
public sealed class StorageMigrationException : Exception
{
    public StorageMigrationException(StorageMigrationFailure failure, int databaseVersion, int supportedVersion, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
        DatabaseVersion = databaseVersion;
        SupportedVersion = supportedVersion;
    }

    public StorageMigrationFailure Failure { get; }

    /// <summary>資料庫目前（也就是失敗之後仍然維持）的版本。</summary>
    public int DatabaseVersion { get; }

    /// <summary>這個應用程式支援的最新版本。</summary>
    public int SupportedVersion { get; }
}
