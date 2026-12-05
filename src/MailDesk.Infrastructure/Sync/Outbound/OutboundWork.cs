using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Sync.Outbound;

/// <summary>
/// 一種寄出類工作（草稿同步、寄件副本）的來源：登錄在相依注入容器中，每個帳號的同步執行者啟動時為自己的帳號建立一個
/// <see cref="IAccountOutboundWork"/>，結束時釋放它。來源本身是整個程序共用的。
/// </summary>
/// <remarks>
/// 寄出類工作需要 IMAP 的命令連線，所以由同步執行者在操作日誌與資料夾命令之後、以及完整一輪的步驟之間依 <see cref="Order"/> 執行，
/// 不另外建立連線。帳號不是連線中、同步中或已同步時不執行。
/// </remarks>
public interface IOutboundWorkSource
{
    /// <summary>
    /// 同一個步驟之間的執行順序，小的先執行（<see cref="OutboundWorkOrder"/>）。順序有意義：寄件副本排在草稿同步之後。
    /// </summary>
    int Order { get; }

    /// <summary>
    /// 為一個帳號的同步執行者建立這種工作。在執行者的建構式中呼叫，不得連網或等待；執行者結束時釋放傳回的物件。
    /// </summary>
    /// <param name="account">帳號。</param>
    /// <param name="host">要求執行者執行寄出類工作的方法；工作在任何執行緒上都可以呼叫。</param>
    IAccountOutboundWork Create(AccountId account, IOutboundWorkHost host);
}

/// <summary>寄出類工作的執行順序。</summary>
public static class OutboundWorkOrder
{
    /// <summary>草稿同步：上傳、取代與刪除伺服器草稿資料夾中的副本。</summary>
    public const int DraftSync = 100;

    /// <summary>寄件副本：在草稿同步之後核對與附加寄出的郵件。</summary>
    public const int SentCopy = 200;
}

/// <summary>同步執行者提供給寄出類工作的喚醒方法。</summary>
public interface IOutboundWorkHost
{
    /// <summary>
    /// 請執行者在下一個步驟之間（或等待中時立即）執行寄出類工作。可以從任何執行緒呼叫、可以重複呼叫；
    /// 帳號沒有連上伺服器時，要求留到恢復連線之後。
    /// </summary>
    void Wake();
}

/// <summary>
/// 一個帳號的一種寄出類工作。由同步執行者建立、只在執行者的迴圈上呼叫 <see cref="RunAsync"/> 與 <see cref="FolderSynced"/>
/// （所以兩者不會同時執行），執行者結束時釋放。
/// </summary>
public interface IAccountOutboundWork : IDisposable
{
    /// <summary>
    /// 執行現在可以做的事。執行者在被喚醒（<see cref="IOutboundWorkHost.Wake"/>）、上一次傳回的到期時間已到，
    /// 或恢復連線之後呼叫。
    /// </summary>
    /// <param name="session">這一次可以使用的命令連線與帳號的資料夾；只在這次呼叫期間有效。</param>
    /// <param name="cancellationToken">應用程式結束時取消（進行中的命令會中斷連線）。</param>
    /// <returns>下一次有時間性的工作的到期時間（例如等待中的重試）；沒有時為 <see langword="null"/>，只靠喚醒。</returns>
    /// <exception cref="Core.Accounts.MailErrorException">
    /// 這個工作無法自己處理的命令失敗（例如伺服器暫時無法服務、驗證被拒）：執行者把它當成帳號層級的失敗，依帳號的規則離線、退避與重試。
    /// </exception>
    Task<DateTimeOffset?> RunAsync(IOutboundSession session, CancellationToken cancellationToken);

    /// <summary>
    /// 一個資料夾剛完成一次成功的同步（含新郵件步驟）。工作需要依同步的結果重新判斷時以 <see cref="IOutboundWorkHost.Wake"/> 要求執行；
    /// 這個方法本身必須立即返回，不得連網或寫入。
    /// </summary>
    /// <param name="folder">資料夾。</param>
    void FolderSynced(FolderId folder);
}

/// <summary>
/// 寄出類工作在一次 <see cref="IAccountOutboundWork.RunAsync"/> 中可以做的事：在命令連線上送出命令（沿用執行者的失敗語意）、
/// 找到帳號的資料夾、要求某個資料夾做一次同步，或重新列出資料夾。
/// </summary>
public interface IOutboundSession
{
    /// <summary>帳號。</summary>
    AccountId Account { get; }

    /// <summary>命令連線的伺服器能力（已套用伺服器特例）。</summary>
    ServerCapabilities Capabilities { get; }

    /// <summary>帳號使用標籤（Gmail）：草稿、收件匣等是標籤，郵件的副本在所有郵件、垃圾郵件或垃圾桶。</summary>
    bool UsesLabels { get; }

    /// <summary>目前列出的、被同步的資料夾（不含標籤）。</summary>
    IReadOnlyList<SyncFolder> Folders { get; }

    /// <summary>被同步的資料夾；不在目前列出的結果中時為 <see langword="null"/>。</summary>
    SyncFolder? FolderById(FolderId folder);

    /// <summary>有這個角色的被同步的資料夾；沒有時為 <see langword="null"/>。</summary>
    SyncFolder? FolderByRole(CollectionRole role);

    /// <summary>
    /// 在命令連線上送出一個命令。命令失敗而連線仍然可用時，原樣擲出 <see cref="Core.Accounts.MailErrorException"/>，由工作決定怎麼處理；
    /// 連線已經中斷時擲出執行者內部的帳號層級失敗（不是 <see cref="Core.Accounts.MailErrorException"/>），工作不要攔截它：
    /// 執行者捨棄連線、依退避重試，閒置過久的連線上第一個命令的網路錯誤立即重新連線、不計入失敗。
    /// </summary>
    /// <param name="command">命令；以傳入的連線執行。連線不屬於它，不要登出或釋放。</param>
    Task<T> CommandAsync<T>(Func<ImapSession, CancellationToken, Task<T>> command);

    /// <summary>沒有傳回值的命令；其餘同 <see cref="CommandAsync{T}"/>。</summary>
    Task CommandAsync(Func<ImapSession, CancellationToken, Task> command);

    /// <summary>
    /// 以 SELECT（讀寫）開啟一個信箱（可以是使用標籤的帳號的標籤信箱）；已經以讀寫開啟同一個信箱時沿用。
    /// 開啟的是被同步的資料夾時，之後連線上的未經請求的刪除與旗標變更照常套用到它的已確認狀態。
    /// </summary>
    /// <param name="path">信箱的完整路徑。</param>
    /// <returns>信箱的 UIDVALIDITY。</returns>
    /// <exception cref="Core.Accounts.MailErrorException">失敗（連線仍可用時）；同 <see cref="CommandAsync{T}"/>。</exception>
    Task<uint> SelectAsync(string path);

    /// <summary>
    /// 要求一個被同步的資料夾立即做一次快速同步（世代、已同步範圍的變更與新郵件），讓剛附加或刪除的副本寫入已確認狀態。
    /// 資料夾層級的失敗依資料夾的退避處理、不擲出；帳號層級的失敗同 <see cref="CommandAsync{T}"/>。
    /// 在完整一輪的步驟之間要求目前的資料夾時，那個資料夾的這一輪結束、下一輪立即開始。
    /// </summary>
    /// <param name="folder">資料夾；不在目前列出的結果中時不做任何事。</param>
    Task SyncFolderAsync(FolderId folder);

    /// <summary>
    /// 重新列出資料夾（例如命令回應資料夾不存在之後）。在完整一輪的步驟之間執行時，這一輪結束、由下一輪以新的清單重新開始。
    /// </summary>
    Task ListFoldersAsync();
}
