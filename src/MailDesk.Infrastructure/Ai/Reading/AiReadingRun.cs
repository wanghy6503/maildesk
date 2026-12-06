using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Reading;

/// <summary>
/// <see cref="IAiReadingRun"/> 的實作：整串的範圍以 <see cref="IThreadContentWatcher"/> 監看討論串，每次通知時重新讀取討論串，
/// 出現建構時沒有的郵件（不含草稿）就是「之後有新郵件」：通知任務（還沒結束時以缺口結束）並引發一次事件。
/// 通知可能很密集：同一時間只有一次讀取，讀取期間的通知合併成之後的一次。
/// </summary>
internal sealed partial class AiReadingRun : IAiReadingRun
{
    private readonly IThreadReader _threads;
    private readonly ILogger _logger;
    private readonly HashSet<MessageId> _known;
    private IDisposable? _subscription;
    private IAiTask? _task;
    private int _newer;
    private int _dirty;
    private int _running;
    private int _disposed;

    /// <param name="request">請求。</param>
    /// <param name="threads">討論串的讀取。</param>
    /// <param name="watcher">討論串的監看；為 <see langword="null"/> 時不監看（單封與選取文字的範圍）。</param>
    /// <param name="logger">日誌。</param>
    public AiReadingRun(AiReadingRequest request, IThreadReader threads, IThreadContentWatcher? watcher, ILogger logger)
    {
        Request = request;
        _threads = threads;
        _logger = logger;
        _known = [.. request.ThreadMessages];
        _subscription = watcher?.Watch(request.Scope.Thread, OnChanged);
    }

    public event EventHandler? NewerMessagesArrived;

    public AiReadingRequest Request { get; }

    public IAiTask Task => Volatile.Read(ref _task) ?? throw new InvalidOperationException("The run has not started.");

    public bool HasNewerMessages => Volatile.Read(ref _newer) == 1;

    /// <summary>任務建立之後交給這次執行；之前已偵測到新郵件時立即通知任務，並檢查一次建構到現在之間的變化。</summary>
    public void Attach(IAiTask task)
    {
        Volatile.Write(ref _task, task);
        if (HasNewerMessages)
        {
            task.ReportSourceChanged();
        }
        else if (_subscription is not null)
        {
            OnChanged();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Interlocked.Exchange(ref _subscription, null)?.Dispose();
        }
    }

    private bool Stopped => Volatile.Read(ref _disposed) == 1 || HasNewerMessages;

    private void OnChanged()
    {
        Volatile.Write(ref _dirty, 1);
        if (!Stopped && Interlocked.CompareExchange(ref _running, 1, 0) == 0)
        {
            _ = System.Threading.Tasks.Task.Run(CheckAsync);
        }
    }

    private async Task CheckAsync()
    {
        try
        {
            while (Interlocked.Exchange(ref _dirty, 0) == 1 && !Stopped)
            {
                ThreadContent? content = await _threads.GetThreadAsync(Request.Scope.Thread, CancellationToken.None).ConfigureAwait(false);
                if (content is not null && content.Messages.Any(message => !message.IsDraft && !_known.Contains(message.Id)))
                {
                    MarkNewer();
                }
            }
        }
#pragma warning disable CA1031 // 監看只影響「之後有新郵件」的標示；讀取失敗記錄後等下一次通知
        catch (Exception exception)
#pragma warning restore CA1031
        {
            CheckFailed(_logger, Request.Scope.Thread.Value, exception.GetType().Name);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }

        // 讀取完成到釋放旗標之間又有通知時，再檢查一次
        if (Volatile.Read(ref _dirty) == 1)
        {
            OnChanged();
        }
    }

    private void MarkNewer()
    {
        if (Interlocked.Exchange(ref _newer, 1) != 0)
        {
            return;
        }

        Volatile.Read(ref _task)?.ReportSourceChanged();
        NewerMessages(_logger, Request.Scope.Thread.Value);
        Interlocked.Exchange(ref _subscription, null)?.Dispose();
        try
        {
            NewerMessagesArrived?.Invoke(this, EventArgs.Empty);
        }
#pragma warning disable CA1031 // 訂閱者的錯誤不能影響監看與任務
        catch (Exception exception)
#pragma warning restore CA1031
        {
            CheckFailed(_logger, Request.Scope.Thread.Value, exception.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Thread {Thread} has a new message after an AI reading action was prepared")]
    private static partial void NewerMessages(ILogger logger, long thread);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checking thread {Thread} for new messages failed with {ExceptionType}")]
    private static partial void CheckFailed(ILogger logger, long thread, string exceptionType);
}
