using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Sending.PostSend;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Sync.Outbound;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sending.SentCopy;

/// <summary>
/// 提交成功之後的一切：每個帳號的同步執行者各有一個寄件副本工作（寄出類工作中排在草稿同步之後），
/// 由它做送出後的處理、核對使用者要求的結果待確認的寄送、依寄件副本狀態機核對與附加寄出的郵件，並刪除晚到的重複副本中自己附加的那一份。
/// </summary>
/// <remarks>
/// 寄送改變時（提交被接受、使用者要求核對或重試副本、帳號改變）喚醒所有帳號的工作，由工作自己讀出要做的事。整個程序一個實例。
/// </remarks>
public sealed class SentCopyWorkSource : IOutboundWorkSource, IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<IOutboundWorkHost> _hosts = [];
    private readonly SubmissionChangeNotifier _notifier;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者；寄件副本的寫入是同步優先級、來源為同步。</param>
    /// <param name="store">寄件副本的狀態機。</param>
    /// <param name="submissions">寄送的入口：核對找到時以它把結果待確認改為已接受。</param>
    /// <param name="postSend">送出後的處理。</param>
    /// <param name="notifier">寄送改變的通知；收到時喚醒工作。</param>
    /// <param name="content">內容檔案區：附加的快照從這裡讀出。</param>
    /// <param name="timeProvider">時間來源。</param>
    /// <param name="loggers">日誌：只記錄寄送識別碼、帳號代碼、步驟、結果與錯誤類別。</param>
    public SentCopyWorkSource(
        IStorageReader reader,
        IStorageWriter writer,
        SentCopyStore store,
        SubmissionService submissions,
        PostSendProcessor postSend,
        SubmissionChangeNotifier notifier,
        ContentStore content,
        TimeProvider timeProvider,
        ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(submissions);
        ArgumentNullException.ThrowIfNull(postSend);
        ArgumentNullException.ThrowIfNull(notifier);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(loggers);
        Reader = reader;
        Writer = writer;
        Store = store;
        Submissions = submissions;
        PostSend = postSend;
        Content = content;
        Time = timeProvider;
        Loggers = loggers;
        _notifier = notifier;
        _notifier.Changed += SubmissionsChanged;
    }

    /// <inheritdoc />
    public int Order => OutboundWorkOrder.SentCopy;

    internal IStorageReader Reader { get; }

    internal IStorageWriter Writer { get; }

    internal SentCopyStore Store { get; }

    internal SubmissionService Submissions { get; }

    internal PostSendProcessor PostSend { get; }

    internal ContentStore Content { get; }

    internal TimeProvider Time { get; }

    internal ILoggerFactory Loggers { get; }

    /// <inheritdoc />
    public IAccountOutboundWork Create(AccountId account, IOutboundWorkHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        lock (_gate)
        {
            _hosts.Add(host);
        }

        return new SentCopyWork(this, account, host);
    }

    public void Dispose() => _notifier.Changed -= SubmissionsChanged;

    /// <summary>工作被執行者釋放：不再喚醒它。</summary>
    internal void Detach(IOutboundWorkHost host)
    {
        lock (_gate)
        {
            _hosts.Remove(host);
        }
    }

    /// <summary>寄送改變了：每個帳號的工作各自讀出要做的事（沒有要做的事時只是幾次資料庫的讀取）。</summary>
    private void SubmissionsChanged(object? sender, EventArgs e)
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
