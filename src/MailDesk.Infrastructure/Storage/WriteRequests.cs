namespace MailDesk.Infrastructure.Storage;

/// <summary>
/// 寫入請求的優先級。佇列先取最高優先級的請求，同一優先級依提交的順序；
/// 執行中的交易不被中斷，所以大量的同步與背景寫入要分成小交易，使用者的操作才不必久等。
/// </summary>
public enum WritePriority
{
    /// <summary>使用者操作、設定、草稿儲存。</summary>
    Interactive = 0,

    /// <summary>新信與增量同步。</summary>
    Sync = 1,

    /// <summary>歷史回補、清除、回收、索引重建。</summary>
    Background = 2,
}

/// <summary>
/// 一次寫入的來源。清單據此區分討論串是因為使用者在這個應用程式中的操作而離開，
/// 還是因為同步、其他用戶端或維護工作而離開。
/// </summary>
public enum ChangeOrigin
{
    /// <summary>使用者在這個應用程式中執行的操作。</summary>
    LocalAction,

    /// <summary>從伺服器同步而來的變動。</summary>
    Sync,

    /// <summary>清除、回收、索引重建等維護工作。</summary>
    Maintenance,
}
