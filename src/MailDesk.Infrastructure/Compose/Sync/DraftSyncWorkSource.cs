using MailDesk.Core.Compose;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Drafts.Sync;
using MailDesk.Infrastructure.Sync.Outbound;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Compose.Sync;

/// <summary>
/// 草稿與伺服器草稿資料夾的同步：每個帳號的同步執行者各有一個草稿同步工作（寄出類工作中的第一個），
/// 由它上傳本機草稿並取代上一份副本、偵測其他用戶端的修改與刪除、建立衝突副本、刪除捨棄與寄出的草稿在伺服器上的副本，
/// 以及核對上傳中當機或回覆遺失的副本。
/// </summary>
/// <remarks>
/// <para>
/// 草稿保存、關閉、捨棄、提交與寄送成功之後要喚醒工作：這裡訂閱草稿的變動通知（撰寫檢視與草稿的寫入在提交後發布）與寄送的改變，
/// 收到時喚醒所有帳號的工作，由工作自己讀出要做的事。整個程序一個實例。
/// </para>
/// <para>
/// 內文與附件的下載服務經由同步的監督者執行，所以在第一次使用時才取得（以 <c>downloads</c> 延後解析），
/// 這個來源與同步執行者因此不互相依賴。
/// </para>
/// </remarks>
public sealed class DraftSyncWorkSource : IOutboundWorkSource, IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<IOutboundWorkHost> _hosts = [];
    private readonly IDisposable _draftChanges;
    private readonly SubmissionChangeNotifier? _submissions;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者；草稿同步的寫入都是同步優先級、來源為同步。</param>
    /// <param name="drafts">草稿儲存。</param>
    /// <param name="feed">草稿的變動通知：同步的寫入提交之後發布（撰寫檢視因此看到伺服器的保存狀態），其他寫入的發布喚醒工作。</param>
    /// <param name="assembler">草稿副本的 MIME 組裝。</param>
    /// <param name="bodies">已下載的內文（採用別人的副本時讀取它的內容）。</param>
    /// <param name="downloads">內文與附件的按需下載；第一次使用時才呼叫。</param>
    /// <param name="content">內容檔案區。</param>
    /// <param name="timeProvider">時間來源。</param>
    /// <param name="loggers">日誌：只記錄草稿識別碼、帳號代碼、步驟、結果與錯誤類別。</param>
    /// <param name="random">衝突副本 Message-ID 的亂數來源（正式環境是密碼學等級的來源）。</param>
    /// <param name="submissions">寄送的改變（提交成功之後草稿的伺服器副本要刪除）；沒有寄送服務時為 <see langword="null"/>。</param>
    public DraftSyncWorkSource(
        IStorageReader reader,
        IStorageWriter writer,
        DraftStore drafts,
        DraftChangeFeed feed,
        IMessageAssembler assembler,
        IMessageBodySource bodies,
        Func<IMessageContentService> downloads,
        ContentStore content,
        TimeProvider timeProvider,
        ILoggerFactory loggers,
        RandomFill random,
        SubmissionChangeNotifier? submissions = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(assembler);
        ArgumentNullException.ThrowIfNull(bodies);
        ArgumentNullException.ThrowIfNull(downloads);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(loggers);
        ArgumentNullException.ThrowIfNull(random);
        Reader = reader;
        Writer = writer;
        Drafts = drafts;
        Store = new DraftSyncStore(drafts, timeProvider);
        Feed = feed;
        Assembler = assembler;
        Bodies = bodies;
        Downloads = downloads;
        Content = content;
        Time = timeProvider;
        Loggers = loggers;
        Random = random;
        _draftChanges = feed.SubscribeAll(_ => WakeAll());
        _submissions = submissions;
        if (submissions is not null)
        {
            submissions.Changed += SubmissionsChanged;
        }
    }

    /// <inheritdoc />
    public int Order => OutboundWorkOrder.DraftSync;

    internal IStorageReader Reader { get; }

    internal IStorageWriter Writer { get; }

    internal DraftStore Drafts { get; }

    internal DraftSyncStore Store { get; }

    internal DraftChangeFeed Feed { get; }

    internal IMessageAssembler Assembler { get; }

    internal IMessageBodySource Bodies { get; }

    internal Func<IMessageContentService> Downloads { get; }

    internal ContentStore Content { get; }

    internal TimeProvider Time { get; }

    internal ILoggerFactory Loggers { get; }

    internal RandomFill Random { get; }

    /// <inheritdoc />
    public IAccountOutboundWork Create(AccountId account, IOutboundWorkHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        lock (_gate)
        {
            _hosts.Add(host);
        }

        return new DraftSyncWork(this, account, host);
    }

    public void Dispose()
    {
        _draftChanges.Dispose();
        if (_submissions is not null)
        {
            _submissions.Changed -= SubmissionsChanged;
        }
    }

    /// <summary>工作被執行者釋放：不再喚醒它。</summary>
    internal void Detach(IOutboundWorkHost host)
    {
        lock (_gate)
        {
            _hosts.Remove(host);
        }
    }

    private void SubmissionsChanged(object? sender, EventArgs e) => WakeAll();

    /// <summary>草稿或寄送改變了：每個帳號的工作各自讀出要做的事（沒有要做的事時只是一次資料庫的讀取）。</summary>
    private void WakeAll()
    {
        IOutboundWorkHost[] hosts;
        lock (_gate)
        {
            hosts = [.. _hosts];
        }

        foreach (IOutboundWorkHost host in hosts)
        {
            host.Wake();
        }
    }
}
