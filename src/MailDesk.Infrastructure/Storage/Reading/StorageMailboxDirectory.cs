using System.Globalization;
using MailDesk.Core.Mailbox;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Reading;

/// <summary>
/// 以郵件資料庫實作的資料夾窗格：帳號、資料夾樹與計數。訂閱變更集，帳號或集合（含計數）有變更時，
/// 在最後一個相關變更集之後 <see cref="Quiet"/>、最遲在第一個之後 <see cref="MaxDelay"/> 引發 <see cref="Changed"/>。
/// </summary>
/// <remarks>
/// 變更集的處理常式在寫入者的執行緒上被呼叫，這裡只記錄與排程，不讀取資料庫；
/// 訂閱者收到通知後以 <see cref="GetAsync"/> 讀取，讀到的一定包含觸發通知的提交。
/// </remarks>
public sealed partial class StorageMailboxDirectory : IMailboxDirectory, IDisposable
{
    /// <summary>最後一個相關變更集之後，等待這麼久沒有新的相關變更集才通知。</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(50);

    /// <summary>第一個相關變更集之後最多等待這麼久，持續的變更也不會讓窗格一直不更新。</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromMilliseconds(200);

    private readonly IStorageReader _reader;
    private readonly TimeProvider _time;
    private readonly ILogger<StorageMailboxDirectory> _logger;
    private readonly ITimer _timer;
    private readonly IDisposable _subscription;

    // 受 _gate 保護：變更集的處理常式與計時器都會存取
    private readonly Lock _gate = new();
    private bool _debouncing;
    private long _firstPending;
    private bool _disposed;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="changes">寫入者發布的變更集。</param>
    /// <param name="timeProvider">通知的去抖動計時。</param>
    /// <param name="logger">日誌；只記錄訂閱者的失敗，不記錄任何帳號或郵件內容。</param>
    public StorageMailboxDirectory(IStorageReader reader, IChangeSetFeed changes, TimeProvider timeProvider, ILogger<StorageMailboxDirectory> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _time = timeProvider;
        _logger = logger;
        _timer = timeProvider.CreateTimer(static state => ((StorageMailboxDirectory)state!).OnDebounceElapsed(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _subscription = changes.Subscribe(OnChangeSet);
    }

    public event EventHandler? Changed;

    /// <summary>
    /// 讀取目前的快照。一般資料夾與標籤的名稱依呼叫端執行緒的 <see cref="CultureInfo.CurrentCulture"/> 排列。
    /// </summary>
    public async ValueTask<MailboxDirectory> GetAsync(CancellationToken cancellationToken)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        DirectoryRows rows = await _reader.ReadAsync(MailboxDirectoryReader.Read, cancellationToken).ConfigureAwait(false);
        return MailboxDirectoryReader.Build(rows, culture);
    }

    /// <summary>取消訂閱與排程；已排定的通知不再引發。</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _subscription.Dispose();
        _timer.Dispose();
    }

    /// <summary>在寫入者的執行緒上被呼叫：只判斷是否相關並排定通知，不讀取資料庫。</summary>
    private void OnChangeSet(ChangeSet changes)
    {
        if (changes.Accounts.Count == 0 && changes.Folders.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            long now = _time.GetTimestamp();
            if (!_debouncing)
            {
                _debouncing = true;
                _firstPending = now;
            }

            TimeSpan untilLatest = MaxDelay - _time.GetElapsedTime(_firstPending, now);
            TimeSpan delay = untilLatest < Quiet ? untilLatest : Quiet;
            _timer.Change(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnDebounceElapsed()
    {
        lock (_gate)
        {
            if (_disposed || !_debouncing)
            {
                return;
            }

            _debouncing = false;
        }

        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
#pragma warning disable CA1031 // 在計時器的執行緒上引發，訂閱者的例外沒有人接得到；記錄後等下一次變更
        catch (Exception exception)
#pragma warning restore CA1031
        {
            NotifyFailed(_logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifying the folder pane of a change failed; it stays as it is until the next change")]
    private static partial void NotifyFailed(ILogger logger, Exception exception);
}
