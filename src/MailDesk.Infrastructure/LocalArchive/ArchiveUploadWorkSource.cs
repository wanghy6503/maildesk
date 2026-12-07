using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Sync.Outbound;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.LocalArchive;

/// <summary>
/// 本機封存郵件的上傳：每個有伺服器的帳號的同步執行者各有一個上傳工作（寄出類工作中排在寄件副本之後），
/// 在命令連線上把要求上傳到這個帳號的郵件附加到目的資料夾。整個程序一個實例。
/// </summary>
/// <remarks>
/// 上傳排在寄出類工作而不是操作日誌：上傳的來源在本機封存、目的在另一個帳號，不符合操作日誌「目標與資料夾屬於同一個帳號」的規則，
/// 而寄出類工作已經提供附加之後以 Message-ID 核對的路徑（與寄件副本相同）。上傳因此不能復原，但出現在活動明細中，可以重試與放棄。
/// 本機封存沒有同步執行者，不會建立上傳工作。
/// </remarks>
public sealed class ArchiveUploadWorkSource : IOutboundWorkSource
{
    /// <summary>寄出類工作的順序：寄件副本（<see cref="OutboundWorkOrder.SentCopy"/>）之後。</summary>
    public const int UploadOrder = 300;

    private readonly Lock _gate = new();
    private readonly List<(AccountId Account, IOutboundWorkHost Host)> _hosts = [];

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者；上傳的寫入是同步優先級、來源為同步。</param>
    /// <param name="store">上傳的狀態機。</param>
    /// <param name="content">內容檔案區：附加的原始內容從這裡讀出。</param>
    /// <param name="timeProvider">時間來源。</param>
    /// <param name="loggers">日誌：只記錄上傳與帳號的識別碼、步驟、狀態與錯誤的類別。</param>
    public ArchiveUploadWorkSource(
        IStorageReader reader,
        IStorageWriter writer,
        ArchiveUploadStore store,
        ContentStore content,
        TimeProvider timeProvider,
        ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(loggers);
        Reader = reader;
        Writer = writer;
        Store = store;
        Content = content;
        Time = timeProvider;
        Loggers = loggers;
    }

    /// <summary>上傳的狀態可能改變（建立、步驟的轉換、重試與放棄）之後引發；可能在任何執行緒上。活動明細以它重新讀取。</summary>
    public event EventHandler? Changed;

    /// <inheritdoc />
    public int Order => UploadOrder;

    internal IStorageReader Reader { get; }

    internal IStorageWriter Writer { get; }

    internal ArchiveUploadStore Store { get; }

    internal ContentStore Content { get; }

    internal TimeProvider Time { get; }

    internal ILoggerFactory Loggers { get; }

    /// <inheritdoc />
    public IAccountOutboundWork Create(AccountId account, IOutboundWorkHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        lock (_gate)
        {
            _hosts.Add((account, host));
        }

        return new ArchiveUploadWork(this, account, host);
    }

    /// <summary>請帳號的上傳工作執行（帳號沒有連線時留到恢復之後）。可以從任何執行緒呼叫。</summary>
    public void Wake(AccountId account)
    {
        IOutboundWorkHost[] hosts;
        lock (_gate)
        {
            hosts = [.. _hosts.Where(entry => entry.Account == account).Select(entry => entry.Host)];
        }

        foreach (IOutboundWorkHost host in hosts)
        {
            host.Wake();
        }
    }

    /// <summary>上傳的狀態改變了：引發 <see cref="Changed"/>。</summary>
    public void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>工作被執行者釋放：不再喚醒它。</summary>
    internal void Detach(IOutboundWorkHost host)
    {
        lock (_gate)
        {
            _hosts.RemoveAll(entry => ReferenceEquals(entry.Host, host));
        }
    }
}
