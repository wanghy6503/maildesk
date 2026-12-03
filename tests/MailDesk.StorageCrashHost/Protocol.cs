using MailDesk.Infrastructure.Storage;

namespace MailDesk.StorageCrashHost;

/// <summary>子程序與測試之間的約定：情境名稱、輸出的訊號與資料量。測試與子程序參考同一份。</summary>
public static class Protocol
{
    /// <summary>第三批的工作寫到一半時暫停（交易尚未提交）。</summary>
    public const string PauseInWork = "pause-in-work";

    /// <summary>第三批的所有交易參與者執行完、提交之前暫停。</summary>
    public const string PauseInParticipant = "pause-in-participant";

    /// <summary>第三批提交之後、變更集發布期間暫停。</summary>
    public const string PauseAfterCommit = "pause-after-commit";

    /// <summary>內容檔案已寫入、參照它的交易尚未執行時暫停。</summary>
    public const string PauseBeforeContentReference = "pause-before-content-reference";

    /// <summary>內容檔案已寫入而且參照已提交之後暫停。</summary>
    public const string PauseAfterContentReference = "pause-after-content-reference";

    /// <summary>以 <see cref="SlowMigrations"/> 升級資料庫，不暫停。</summary>
    public const string Migrate = "migrate";

    public const string Paused = "paused";

    public const string Migrating = "migrating";

    public const string Migrated = "migrated";

    /// <summary>每批的郵件數。</summary>
    public const int BatchSize = 50;

    public const string BodyText = "Body written by the crash host.";

    /// <summary>測試用的第二版 schema 的資料表，移轉完成時恰好有 <see cref="FillerRows"/> 列。</summary>
    public const string FillerTable = "crash_filler";

    /// <summary>讓移轉的交易持續數秒、並在提交之前就把未提交的頁面寫進 WAL 的資料量。</summary>
    public const int FillerRows = 1_000_000;

    /// <summary>產品的移轉之後再加一個需要數秒的測試用移轉。</summary>
    public static IReadOnlyList<Migration> SlowMigrations { get; } =
    [
        .. StorageSchema.Migrations,
        new Migration(
            StorageSchema.LatestVersion + 1,
            "crash_filler",
            $"""
            CREATE TABLE {FillerTable} (id INTEGER PRIMARY KEY, payload TEXT NOT NULL) STRICT;
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < {FillerRows})
            INSERT INTO {FillerTable} (id, payload) SELECT i, printf('%.80c', 'x') FROM n;
            """),
    ];
}
