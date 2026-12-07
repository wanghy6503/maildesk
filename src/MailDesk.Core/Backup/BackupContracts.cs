using System.Globalization;
using MailDesk.Core.Restore;
using MailDesk.Core.Sending;

namespace MailDesk.Core.Backup;

/// <summary>備份的估計、清單與還原的盤點共用的各類資料數量。</summary>
/// <param name="Accounts">帳號數（含本機封存帳號）。</param>
/// <param name="Messages">郵件數：至少有一份副本的郵件，不含編輯中草稿在清單中的本機草稿郵件與被它取代的伺服器副本。</param>
/// <param name="Drafts">編輯中的草稿數。</param>
/// <param name="Outbox">待寄匣中的寄送數，所有狀態合計（含 24 小時內已寄出而仍保留的）。</param>
/// <param name="LocalSchedules">等待中或已錯過的本機排程數（延後寄送、稍後處理、未回覆提醒）。</param>
/// <param name="Rules">規則數。</param>
/// <param name="Templates">範本數。</param>
/// <param name="Contacts">手動建立的聯絡人數。</param>
/// <param name="LocalArchiveMessages">本機封存的郵件數。</param>
public sealed record BackupCounts(
    int Accounts,
    int Messages,
    int Drafts,
    int Outbox,
    int LocalSchedules,
    int Rules,
    int Templates,
    int Contacts,
    int LocalArchiveMessages)
{
    /// <summary>沒有任何資料。</summary>
    public static BackupCounts Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>
    /// 沒有任何帳號、草稿、待寄與本機封存的郵件：只有這時可以把備份還原到這個設定檔，換入之後不會讓任何使用者資料只剩下備份前的版本。
    /// </summary>
    public bool HasNoUserData => Accounts == 0 && Drafts == 0 && Outbox == 0 && LocalArchiveMessages == 0;
}

/// <summary>盤點中的一個帳號。</summary>
/// <param name="DisplayName">帳號的顯示名稱。</param>
/// <param name="Address">帳號的電子郵件位址；本機封存帳號可以是空字串。</param>
public sealed record BackupAccount(string DisplayName, string Address);

/// <summary>某個提交狀態的寄送數。</summary>
public sealed record BackupOutboxState(SubmissionState State, int Count);

/// <summary>
/// 建立備份之前的估計：各部分未壓縮的大小與內容檔案數。內容檔案依參照它的來源分成兩類：
/// 被任何不可回收的來源參照的（草稿、待寄、本機封存與簽名、範本的圖片）是使用者的內容，兩種範圍都包含；
/// 只被可回收的來源參照的（已下載的郵件內文與附件）只有完整快照包含。衍生內容與 AI 結果快取都不計入。
/// </summary>
/// <param name="Counts">各類資料的數量。</param>
/// <param name="SettingsBytes">設定檔的大小；沒有設定檔時為 0。</param>
/// <param name="DatabaseBytes">郵件資料庫扣掉空頁之後的大小；實際的快照另外清空衍生內容與 AI 結果快取，會再小一些。</param>
/// <param name="UserContentFiles">使用者的內容檔案數。</param>
/// <param name="UserContentBytes">使用者的內容檔案合計的大小。</param>
/// <param name="DownloadedContentFiles">只有完整快照包含的內容檔案數。</param>
/// <param name="DownloadedContentBytes">只有完整快照包含的內容檔案合計的大小。</param>
public sealed record BackupEstimate(
    BackupCounts Counts,
    long SettingsBytes,
    long DatabaseBytes,
    int UserContentFiles,
    long UserContentBytes,
    int DownloadedContentFiles,
    long DownloadedContentBytes)
{
    /// <summary>以這個範圍備份時未壓縮的總大小。</summary>
    public long BytesFor(BackupScope scope) => SettingsBytes + DatabaseBytes + UserContentBytes + (scope == BackupScope.FullSnapshot ? DownloadedContentBytes : 0);

    /// <summary>以這個範圍備份時包含的內容檔案數。</summary>
    public int ContentFilesFor(BackupScope scope) => UserContentFiles + (scope == BackupScope.FullSnapshot ? DownloadedContentFiles : 0);
}

/// <summary>建立備份的階段。</summary>
public enum BackupStage
{
    /// <summary>以資料庫的線上備份取得郵件資料庫的快照（應用程式照常寫入）。</summary>
    Snapshot,

    /// <summary>把設定檔、資料庫快照與內容檔案寫進備份檔。</summary>
    Writing,

    /// <summary>重新讀取寫好的備份檔，驗證每個項目。</summary>
    Verifying,
}

/// <summary>建立備份的進度。</summary>
/// <param name="Stage">目前的階段。</param>
/// <param name="CompletedBytes">這個階段已處理的位元組數。</param>
/// <param name="TotalBytes">這個階段要處理的位元組數。</param>
public readonly record struct BackupProgress(BackupStage Stage, long CompletedBytes, long TotalBytes);

/// <summary>建立完成的備份。</summary>
/// <param name="FilePath">備份檔的完整路徑。</param>
/// <param name="FileBytes">備份檔（壓縮後）的大小。</param>
/// <param name="Scope">範圍。</param>
/// <param name="ContentFiles">包含的內容檔案數。</param>
/// <param name="MissingContentFiles">應該包含、但找不到或內容與雜湊不符而沒有包含的內容檔案數；記在備份的清單中，還原的盤點會顯示。</param>
public sealed record BackupResult(string FilePath, long FileBytes, BackupScope Scope, int ContentFiles, int MissingContentFiles);

/// <summary>無法建立備份的原因。</summary>
public enum BackupFailure
{
    /// <summary>沒有寫入目的地的權限，或目的地是唯讀的。</summary>
    AccessDenied,

    /// <summary>目的地或設定檔所在的磁碟空間不足。</summary>
    DiskFull,

    /// <summary>寫完之後重新讀取，備份檔的內容與寫入的不同（例如儲存裝置的錯誤）。</summary>
    VerificationFailed,

    /// <summary>其他原因（例如郵件資料庫無法讀取）；詳細的原因在日誌中。</summary>
    Failed,
}

/// <summary>建立備份失敗；暫存檔已經刪除，目的地沒有被建立或改變。</summary>
public sealed class BackupException : Exception
{
    public BackupException()
    {
    }

    public BackupException(string message)
        : base(message)
    {
    }

    public BackupException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <param name="failure">失敗的原因。</param>
    /// <param name="message">英文的說明（日誌用），不含路徑與內容。</param>
    /// <param name="innerException">原本的例外。</param>
    public BackupException(BackupFailure failure, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
    }

    /// <summary>失敗的原因。</summary>
    public BackupFailure Failure { get; } = BackupFailure.Failed;
}

/// <summary>
/// 建立備份（設定中心「資料與維護」的「備份」頁使用）。備份檔是單一個 ZIP 格式的檔案，包含清單、設定檔、
/// 郵件資料庫的快照與範圍內的內容檔案；不包含機密、日誌、暫存檔、衍生內容與 AI 結果快取，也沒有加密。
/// </summary>
/// <remarks>可以從任何執行緒呼叫；同一時間只應建立一個備份（介面一次只允許一個）。</remarks>
public interface IBackupService
{
    /// <summary>
    /// 建立前的估計：兩種範圍的大小與各類資料的數量。在背景讀取，不寫入任何東西。
    /// </summary>
    /// <exception cref="OperationCanceledException">已取消。</exception>
    Task<BackupEstimate> EstimateAsync(CancellationToken cancellationToken = default);

    /// <summary>建議的備份檔名：<c>MailDesk-backup-&lt;當地時間的 yyyyMMdd-HHmm&gt;.mdbackup</c>。</summary>
    string SuggestFileName();

    /// <summary>
    /// 建立備份檔。郵件資料庫以線上備份取得快照，期間應用程式照常寫入；要包含的內容檔案依快照中的參照決定，
    /// 複製時驗證雜湊，找不到或不符的記入清單而不中止。先寫到目的地旁的暫存檔（目的地加上 <c>.partial</c>），
    /// 寫完後重新讀取驗證每個項目，通過才改為正式的檔名（已存在的同名檔案被取代）。
    /// </summary>
    /// <param name="scope">範圍。</param>
    /// <param name="destinationPath">備份檔的完整路徑；所在的資料夾必須存在。</param>
    /// <param name="progress">進度；在背景執行緒上回報。</param>
    /// <param name="cancellationToken">取消時刪除暫存檔，目的地不變。</param>
    /// <exception cref="BackupException">無法建立；暫存檔已刪除。</exception>
    /// <exception cref="OperationCanceledException">已取消；暫存檔已刪除。</exception>
    Task<BackupResult> CreateAsync(BackupScope scope, string destinationPath, IProgress<BackupProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>檢查並盤點過的備份檔：建立的時間與版本、範圍，以及將還原的內容。</summary>
/// <param name="FilePath">備份檔的完整路徑。</param>
/// <param name="CreatedAt">備份建立的時間。</param>
/// <param name="AppVersion">建立備份的 MailDesk 版本。</param>
/// <param name="SchemaVersion">備份中郵件資料庫的 schema 版本；不會比這個版本的應用程式支援的新。</param>
/// <param name="Scope">範圍。</param>
/// <param name="Accounts">帳號（名稱與位址），依帳號的排列順序。</param>
/// <param name="Counts">各類資料的數量。</param>
/// <param name="Outbox">待寄依提交狀態的數量；沒有寄送的狀態不列出。</param>
/// <param name="ContentFiles">備份中的內容檔案數。</param>
/// <param name="MissingContentFiles">建立備份時找不到或不符、沒有包含的內容檔案數。</param>
public sealed record BackupInspection(
    string FilePath,
    DateTimeOffset CreatedAt,
    string AppVersion,
    int SchemaVersion,
    BackupScope Scope,
    IReadOnlyList<BackupAccount> Accounts,
    BackupCounts Counts,
    IReadOnlyList<BackupOutboxState> Outbox,
    int ContentFiles,
    int MissingContentFiles)
{
    /// <summary>還原的來源：寫入還原的資料庫，顯示在還原核對。</summary>
    public RestoreOrigin Origin => new(CreatedAt, Scope, AppVersion);
}

/// <summary>還原的階段。</summary>
public enum RestoreStage
{
    /// <summary>讀取備份檔並驗證每個項目的雜湊（不寫入任何東西）。</summary>
    Verifying,

    /// <summary>把項目寫到目標，寫入時再驗證一次雜湊。</summary>
    Extracting,

    /// <summary>把郵件資料庫移轉到目前的版本。</summary>
    Migrating,

    /// <summary>建立還原後的暫停並檢查資料庫的完整性。</summary>
    Preparing,
}

/// <summary>還原或檢查的進度。</summary>
/// <param name="Stage">目前的階段。</param>
/// <param name="CompletedBytes">這個階段已處理的位元組數；移轉與準備沒有位元組的進度，兩者都是 0。</param>
/// <param name="TotalBytes">這個階段要處理的位元組數。</param>
public readonly record struct RestoreProgress(RestoreStage Stage, long CompletedBytes, long TotalBytes);

/// <summary>無法檢查或還原的原因。</summary>
public enum RestoreFailure
{
    /// <summary>不是 MailDesk 的備份檔（不是 ZIP 格式，或沒有清單）。</summary>
    NotABackup,

    /// <summary>備份檔的格式比這個版本的 MailDesk 新。</summary>
    NewerFormat,

    /// <summary>備份中的郵件資料庫比這個版本的 MailDesk 新。</summary>
    NewerSchema,

    /// <summary>備份檔已經損毀或被修改：清單、任一個項目的大小或雜湊不符，或缺少、多出項目。</summary>
    Damaged,

    /// <summary>無法讀取備份檔（不存在、沒有權限或被其他程式使用中）。</summary>
    Unreadable,

    /// <summary>目標資料夾已經有檔案；還原只寫入不存在或空的資料夾。</summary>
    TargetNotEmpty,

    /// <summary>目標資料夾在目前的設定檔之中。</summary>
    TargetInsideProfile,

    /// <summary>目標的路徑不合法。</summary>
    TargetInvalid,

    /// <summary>目前的設定檔已有帳號、草稿、待寄或本機封存的郵件，不能還原到這裡。</summary>
    CurrentProfileNotEmpty,

    /// <summary>沒有寫入目標的權限。</summary>
    AccessDenied,

    /// <summary>目標所在的磁碟空間不足。</summary>
    DiskFull,

    /// <summary>郵件資料庫無法移轉到目前的版本。</summary>
    MigrationFailed,

    /// <summary>其他原因；詳細的原因在日誌中。</summary>
    Failed,
}

/// <summary>檢查或還原失敗；還原寫入的檔案都已經移除（目標資料夾由還原建立時一併移除）。</summary>
public sealed class RestoreException : Exception
{
    public RestoreException()
    {
    }

    public RestoreException(string message)
        : base(message)
    {
    }

    public RestoreException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <param name="failure">失敗的原因。</param>
    /// <param name="message">英文的說明（日誌用），不含路徑與內容。</param>
    /// <param name="item">有問題的項目在備份檔中的路徑（例如 <c>mail.db</c>）；與單一項目無關時為 <see langword="null"/>。</param>
    /// <param name="innerException">原本的例外。</param>
    public RestoreException(RestoreFailure failure, string message, string? item = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
        Item = item;
    }

    /// <summary>失敗的原因。</summary>
    public RestoreFailure Failure { get; } = RestoreFailure.Failed;

    /// <summary>有問題的項目在備份檔中的路徑；與單一項目無關時為 <see langword="null"/>。</summary>
    public string? Item { get; }
}

/// <summary>還原到新資料夾的結果。</summary>
/// <param name="ProfileDirectory">還原的設定檔目錄（完整路徑）；以 <c>--profile</c> 啟動另一個執行個體開啟它。</param>
public sealed record RestoredProfile(string ProfileDirectory);

/// <summary>
/// 檢查備份檔與還原（設定中心「資料與維護」的「還原」頁使用）。還原永遠不覆寫有資料的設定檔：
/// 目標是新的空資料夾（另一個設定檔），或在目前的設定檔沒有任何使用者資料時換入目前的設定檔（重新啟動時換入）。
/// 還原的設定檔從第一次開啟起處於還原後的暫停。
/// </summary>
/// <remarks>可以從任何執行緒呼叫；同一時間只應進行一個還原。</remarks>
public interface IRestoreService
{
    /// <summary>
    /// 檢查並盤點備份檔：格式版本（較新的拒絕）、清單的完整性、每個項目的大小與雜湊、資料庫的 schema 版本（較新的拒絕）。
    /// 只讀取，不寫入任何東西。
    /// </summary>
    /// <param name="backupPath">備份檔的完整路徑。</param>
    /// <param name="progress">驗證的進度；在背景執行緒上回報。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="RestoreException">檔案不是可以還原的備份（<see cref="RestoreException.Failure"/> 說明原因）。</exception>
    /// <exception cref="OperationCanceledException">已取消。</exception>
    Task<BackupInspection> InspectAsync(string backupPath, IProgress<RestoreProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>目前的設定檔沒有任何帳號、草稿、待寄與本機封存的郵件，可以把備份還原到這裡。</summary>
    Task<bool> CanRestoreIntoCurrentProfileAsync(CancellationToken cancellationToken = default);

    /// <summary>預設的目標：<c>%LOCALAPPDATA%\MailDesk-restored-&lt;當地時間的 yyyyMMdd-HHmm&gt;</c>；已存在時加上序號。</summary>
    string SuggestNewProfileFolder();

    /// <summary>檢查目標資料夾能不能用來還原；可以時傳回 <see langword="null"/>，否則傳回原因（不建立任何東西）。</summary>
    RestoreFailure? CheckTarget(string targetFolder);

    /// <summary>
    /// 還原到新的資料夾：目標必須不存在或是空的資料夾，而且不在目前的設定檔之中。寫入時再次驗證每個項目，
    /// 把資料庫移轉到目前的版本並建立還原後的暫停。任何一步失敗都移除寫入的檔案（目標資料夾由這裡建立時一併移除）。
    /// </summary>
    /// <param name="backupPath">備份檔的完整路徑。</param>
    /// <param name="targetFolder">目標資料夾。</param>
    /// <param name="progress">進度；在背景執行緒上回報。</param>
    /// <param name="cancellationToken">取消時同樣移除寫入的檔案。</param>
    /// <exception cref="RestoreException">無法還原（原因見 <see cref="RestoreException.Failure"/>）。</exception>
    /// <exception cref="OperationCanceledException">已取消。</exception>
    Task<RestoredProfile> RestoreToNewFolderAsync(string backupPath, string targetFolder, IProgress<RestoreProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 還原到目前的設定檔：只在目前的設定檔沒有任何使用者資料時允許。還原結果完整寫到設定檔中的暫存區並驗證、寫入完成標記；
    /// 之後呼叫端要重新啟動應用程式，新的程序在開啟資料庫之前換入暫存區，原有的檔案移到 <c>before-restore-&lt;時間&gt;</c> 資料夾保留。
    /// 失敗時刪除暫存區。
    /// </summary>
    /// <exception cref="RestoreException">無法還原（原因見 <see cref="RestoreException.Failure"/>）。</exception>
    /// <exception cref="OperationCanceledException">已取消；暫存區已刪除。</exception>
    Task RestoreIntoCurrentProfileAsync(string backupPath, IProgress<RestoreProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>刪除等待換入的暫存區（例如無法重新啟動時），之後的啟動不會換入任何東西。沒有暫存區時不做任何事。</summary>
    void DiscardPendingRestore();
}

/// <summary>啟動時換入還原暫存區的結果。</summary>
public enum RestoreSwapStatus
{
    /// <summary>沒有等待換入的暫存區。</summary>
    None,

    /// <summary>已換入；原有的檔案在 <see cref="RestoreSwapOutcome.SetAsideFolder"/>。</summary>
    Applied,

    /// <summary>換入的途中失敗，原有的檔案已恢復；啟動照常以原有的資料進行。暫存區已刪除。</summary>
    RolledBack,

    /// <summary>暫存區沒有完成標記（還原沒有寫完就中斷），已刪除。</summary>
    Discarded,

    /// <summary>
    /// 暫存之後目前的設定檔有了帳號、草稿或待寄（或無法確認），為了不把它們移開而沒有換入；暫存區已刪除，啟動照常以原有的資料進行。
    /// </summary>
    Refused,
}

/// <summary>啟動時換入還原暫存區的結果。</summary>
/// <param name="Status">結果。</param>
/// <param name="SetAsideFolder">保留原有檔案的資料夾名稱（在設定檔目錄之中）；沒有時為 <see langword="null"/>。</param>
public sealed record RestoreSwapOutcome(RestoreSwapStatus Status, string? SetAsideFolder)
{
    /// <summary>沒有等待換入的暫存區。</summary>
    public static RestoreSwapOutcome None { get; } = new(RestoreSwapStatus.None, null);
}

/// <summary>備份檔與還原的設定檔資料夾的命名。</summary>
public static class BackupNames
{
    /// <summary>備份檔的副檔名。</summary>
    public const string Extension = ".mdbackup";

    /// <summary>備份檔名：<c>MailDesk-backup-&lt;yyyyMMdd-HHmm&gt;.mdbackup</c>（傳入的時間是當地時間）。</summary>
    public static string BackupFileName(DateTimeOffset localTime) =>
        "MailDesk-backup-" + localTime.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + Extension;

    /// <summary>還原的設定檔資料夾名稱：<c>MailDesk-restored-&lt;yyyyMMdd-HHmm&gt;</c>（傳入的時間是當地時間）。</summary>
    public static string RestoredFolderName(DateTimeOffset localTime) =>
        "MailDesk-restored-" + localTime.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
}
