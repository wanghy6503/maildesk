using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Reading;

namespace MailDesk.Presentation.ActivityDetails;

/// <summary>
/// 閱讀區上方的行內通知與標頭的待同步圖示：顯示中的討論串有失敗的變更時說明動作與原因，並提供重試與放棄。
/// </summary>
/// <remarks>
/// <para>
/// 顯示的討論串改變、日誌改變或延遲到期時重新判斷一次。主視窗與獨立閱讀視窗各有一個，
/// 各自跟著自己的閱讀區。沒有操作日誌時永遠沒有通知也沒有圖示。
/// </para>
/// <para>只能在介面執行緒上呼叫。</para>
/// </remarks>
public sealed class ReadingActivityNotice : ObservableObject, IDisposable
{
    private readonly ReadingViewModel _reading;
    private readonly ActivityViewModel _activity;
    private readonly IOperationActivity? _operations;
    private readonly PendingSyncTracker _pendingSync;
    private readonly Action<Exception> _onFailure;
    private CancellationToken _cancellation = CancellationToken.None;
    private ActivityBatch? _failed;
    private bool _isPendingSync;
    private bool _running;
    private bool _again;
    private bool _disposed;

    /// <param name="reading">閱讀區；顯示中的討論串取自它。</param>
    /// <param name="activity">活動明細；重試、放棄與待同步的狀態經由它。</param>
    /// <param name="operations">操作日誌的活動明細；沒有日誌時為 <see langword="null"/>。</param>
    /// <param name="timeProvider">時間與計時器的來源；待同步圖示的延遲用它。</param>
    /// <param name="uiContext">計時器到期的通知要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取失敗時呼叫。</param>
    public ReadingActivityNotice(
        ReadingViewModel reading,
        ActivityViewModel activity,
        IOperationActivity? operations,
        TimeProvider timeProvider,
        SynchronizationContext uiContext,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(onFailure);
        _reading = reading;
        _activity = activity;
        _operations = operations;
        _onFailure = onFailure;
        _pendingSync = new PendingSyncTracker(timeProvider, uiContext);
        _pendingSync.Elapsed += OnSourceChanged;
        RetryCommand = new AsyncRelayCommand(RetryAsync, () => _failed is not null);
        AbandonCommand = new AsyncRelayCommand(AbandonAsync, () => _failed is not null);
    }

    /// <summary>通知或待同步的標示改變之後引發（已在介面執行緒上）。</summary>
    public event EventHandler? Changed;

    /// <summary>顯示中的討論串有失敗的變更。</summary>
    public bool HasNotice => _failed is not null;

    /// <summary>通知說明的批次：顯示中的討論串最早的失敗批次；沒有通知時為 <see langword="null"/>。</summary>
    public ActivityBatch? Batch => _failed;

    public string Title { get; } = ActivityText.NoticeTitle;

    /// <summary>動作與失敗的原因；沒有通知時為 <see langword="null"/>。</summary>
    public string? Message => _failed is { } batch ? ActivityText.Notice(batch) : null;

    /// <summary>重試不可用的原因；可用或沒有通知時為 <see langword="null"/>。</summary>
    public string? RetryUnavailableReason => _failed is { CanRetry: false } ? ActivityText.RetryUnavailable : null;

    public string RetryLabel { get; } = ActivityText.Retry;

    public string AbandonLabel { get; } = ActivityText.Abandon;

    /// <summary>標頭顯示待同步的圖示：有還沒送出的變更，而且變更已經建立一段時間。</summary>
    public bool IsPendingSync
    {
        get => _isPendingSync;
        private set => SetProperty(ref _isPendingSync, value);
    }

    /// <summary>待同步圖示的說明文字。</summary>
    public string PendingSyncText { get; private set; } = string.Empty;

    /// <summary>最近一次讀取；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>重試通知說明的批次；不能重試時只說明原因，不送出任何變更。</summary>
    public IAsyncRelayCommand RetryCommand { get; }

    /// <summary>放棄通知說明的批次。</summary>
    public IAsyncRelayCommand AbandonCommand { get; }

    /// <summary>開始追蹤閱讀區與日誌。只呼叫一次。</summary>
    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        _cancellation = cancellationToken;
        _reading.ThreadShown += OnSourceChanged;
        _reading.Cleared += OnSourceChanged;
        _activity.Changed += OnSourceChanged;
        Refresh();
        return CurrentLoad;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _reading.ThreadShown -= OnSourceChanged;
        _reading.Cleared -= OnSourceChanged;
        _activity.Changed -= OnSourceChanged;
        _pendingSync.Elapsed -= OnSourceChanged;
        _pendingSync.Dispose();
    }

    private void OnSourceChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        if (_running)
        {
            _again = true;
            return;
        }

        _running = true;
        CurrentLoad = RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            do
            {
                _again = false;
                await LoadAsync();
            }
            while (_again && !_disposed);
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉
        }
#pragma warning disable CA1031 // 讀取失敗的回報方式由呼叫端決定
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onFailure(exception);
        }
        finally
        {
            _running = false;
        }
    }

    private async Task LoadAsync()
    {
        ThreadId? thread = _reading.Thread;
        ActivityBatch? failed = null;
        if (thread is { } shown && _operations is not null)
        {
            // 同一個討論串可能有多個失敗的批次；通知只說明最早的那一個，處理完之後換下一個
            IReadOnlyList<ActivityBatch> batches = await _operations.GetFailedBatchesAsync(shown, _cancellation);
            failed = batches.Count > 0 ? batches[0] : null;
        }

        if (_disposed)
        {
            return;
        }

        bool pending = thread is { } current && _pendingSync.IsVisible(current, _activity.IsPendingSync(current));
        string text = _activity.PendingSyncText(_reading.Account);
        _failed = failed;
        PendingSyncText = text;
        IsPendingSync = pending;
        RetryCommand.NotifyCanExecuteChanged();
        AbandonCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasNotice));
        OnPropertyChanged(nameof(Batch));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(RetryUnavailableReason));
        OnPropertyChanged(nameof(PendingSyncText));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private Task RetryAsync() => _failed is { } batch ? _activity.RetryAsync(batch) : Task.CompletedTask;

    private Task AbandonAsync() => _failed is { } batch ? _activity.AbandonAsync(batch.Batch) : Task.CompletedTask;
}
