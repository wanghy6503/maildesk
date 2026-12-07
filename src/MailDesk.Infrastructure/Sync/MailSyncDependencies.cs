using MailDesk.Core.Accounts;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync.Outbound;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sync;

/// <summary>同步執行者與監督者使用的元件。所有帳號的執行者共用同一組。</summary>
public sealed record MailSyncDependencies
{
    /// <summary>帳號的連線設定。</summary>
    public required IAccountSettingsStore Settings { get; init; }

    /// <summary>連線前確認憑證可以取得（機密無法解密時直接需要重新授權）。</summary>
    public required IMailCredentialSource Credentials { get; init; }

    /// <summary>建立 IMAP 連線。</summary>
    public required IImapSessionFactory Sessions { get; init; }

    /// <summary>單一寫入者。</summary>
    public required IStorageWriter Writer { get; init; }

    /// <summary>唯讀連線。</summary>
    public required IStorageReader Reader { get; init; }

    /// <summary>郵件儲存（同時是寫入者的交易參與者）。</summary>
    public required MailStore Store { get; init; }

    /// <summary>
    /// 操作日誌的寫入端：執行者以它取得可以執行的郵件操作、寫入結果與繫結。
    /// 為 <see langword="null"/> 時執行者只同步，不送出任何寫入類命令（只驗證同步的測試環境）。
    /// </summary>
    public OperationLog? Operations { get; init; }

    /// <summary>
    /// 變更集的訂閱：來源是本機操作的提交之後喚醒該帳號的執行者，剛寫入的意圖才會立即送出，
    /// 不必等下一次排程的同步。為 <see langword="null"/> 時只在每一輪開始與排定的重試時間檢查日誌。
    /// </summary>
    public IChangeSetFeed? Changes { get; init; }

    /// <summary>
    /// 寄出類工作（草稿同步、寄件副本）的來源：每個執行者為自己的帳號各建立一個，在操作日誌與資料夾命令之後依順序執行。
    /// 預設沒有任何來源，執行者只同步與送出郵件操作。
    /// </summary>
    public IReadOnlyList<IOutboundWorkSource> Outbound { get; init; } = [];

    /// <summary>內容檔案區：清除孤兒之後刪除不再被參照的檔案。</summary>
    public required ContentStore Content { get; init; }

    /// <summary>參照內容檔案的所有來源。</summary>
    public required IReadOnlyList<IContentReferenceSource> ContentSources { get; init; }

    /// <summary>所有計時的來源：退避、期限、排程與去抖動。</summary>
    public required TimeProvider Time { get; init; }

    /// <summary>日誌。</summary>
    public required ILoggerFactory Loggers { get; init; }

    /// <summary>作業系統回報的網路可用性。</summary>
    public required INetworkAvailability Network { get; init; }

    /// <summary>退避的亂數來源，傳回 0 以上、小於 1 的值；測試可以固定它。</summary>
    public Func<double> Random { get; init; } = System.Random.Shared.NextDouble;

    /// <summary>
    /// 還原後的暫停：暫停中監督者不啟動執行者；執行者本身也不送出郵件操作、不執行寄出類工作（草稿同步、寄件副本），
    /// 解除時才開始。為 <see langword="null"/> 時不檢查（不會由還原建立的環境）。
    /// </summary>
    public IRestoreHold? RestoreHold { get; init; }
}
