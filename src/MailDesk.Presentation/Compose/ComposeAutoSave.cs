namespace MailDesk.Presentation.Compose;

/// <summary>一次保存的結果，決定自動儲存接下來怎麼做。</summary>
internal enum ComposeSaveOutcome
{
    /// <summary>已寫入。</summary>
    Saved,

    /// <summary>現在無法取得內容（輸入法組字中、編輯器還沒就緒）：稍後再試。</summary>
    Retry,

    /// <summary>寫入失敗（例如資料庫錯誤）：內容仍未保存，下一次改變或關閉時再試。</summary>
    Failed,

    /// <summary>不能再保存（另一個檢視寫入了新的修訂、草稿已不是編輯中）：停止自動儲存。</summary>
    Stopped,
}

/// <summary>
/// 撰寫檢視的自動儲存：內容改變後 300 毫秒沒有新的改變，或距離第一個還沒保存的改變已 2 秒時保存一次；
/// 保存進行中又有新的改變時，完成後立即再保存一次。關閉、彈出、寄送、切換身分與附件改變時以 <see cref="FlushAsync"/> 立即保存。
/// </summary>
/// <remarks>
/// 「2 秒」從第一個還沒保存的改變起算，所以連續輸入時每 2 秒保存一次，閒置後的第一個改變也不會立即觸發保存。
/// 計時器的回呼轉到介面執行緒；所有成員只能在介面執行緒上使用。
/// </remarks>
internal sealed class ComposeAutoSave : IDisposable
{
    /// <summary>沒有新的改變多久之後保存。</summary>
    public static readonly TimeSpan QuietPeriod = TimeSpan.FromMilliseconds(300);

    /// <summary>第一個還沒保存的改變最多等多久就保存。</summary>
    public static readonly TimeSpan LongestDelay = TimeSpan.FromSeconds(2);

    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly Func<Task<ComposeSaveOutcome>> _save;
    private readonly ITimer _timer;
    private Task<ComposeSaveOutcome>? _current;
    private long _firstDirtyAt;
    private bool _dirty;
    private bool _disposed;

    public ComposeAutoSave(TimeProvider time, SynchronizationContext ui, Func<Task<ComposeSaveOutcome>> save)
    {
        _time = time;
        _ui = ui;
        _save = save;
        _timer = time.CreateTimer(_ => _ui.Post(_ => _ = RunAsync(), null), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>有還沒保存的改變。</summary>
    public bool IsDirty => _dirty;

    /// <summary>保存進行中。</summary>
    public bool IsSaving => _current is not null;

    /// <summary>已停止：之後的改變不再保存。</summary>
    public bool IsStopped { get; private set; }

    /// <summary>內容改變了。</summary>
    public void Changed()
    {
        if (IsStopped || _disposed)
        {
            return;
        }

        if (!_dirty)
        {
            _dirty = true;
            _firstDirtyAt = _time.GetTimestamp();
        }

        if (_current is null)
        {
            Schedule();
        }
    }

    /// <summary>停止自動儲存；之後的改變與 <see cref="FlushAsync"/> 都不再保存。</summary>
    public void Stop()
    {
        IsStopped = true;
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// 立即保存：等待進行中的保存，有還沒保存的改變時再保存，直到沒有還沒保存的改變。
    /// 傳回所有改變都已保存（或本來就沒有）；保存失敗、無法取得內容或已停止時為 <see langword="false"/>。
    /// </summary>
    public async Task<bool> FlushAsync()
    {
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        while (true)
        {
            if (_current is { } running)
            {
                await running.ConfigureAwait(true);
                continue;
            }

            if (IsStopped)
            {
                return !_dirty;
            }

            if (!_dirty)
            {
                return true;
            }

            if (await SaveOnceAsync().ConfigureAwait(true) != ComposeSaveOutcome.Saved)
            {
                return false;
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
    }

    private void Schedule()
    {
        TimeSpan waited = _time.GetElapsedTime(_firstDirtyAt);
        TimeSpan untilLongest = LongestDelay - waited;
        TimeSpan due = untilLongest < QuietPeriod ? untilLongest : QuietPeriod;
        _timer.Change(due < TimeSpan.Zero ? TimeSpan.Zero : due, Timeout.InfiniteTimeSpan);
    }

    private async Task RunAsync()
    {
        if (_disposed || IsStopped || _current is not null || !_dirty)
        {
            return;
        }

        ComposeSaveOutcome outcome = await SaveOnceAsync().ConfigureAwait(true);
        if (_disposed || IsStopped)
        {
            return;
        }

        switch (outcome)
        {
            case ComposeSaveOutcome.Saved when _dirty:
                // 保存進行中又有新的改變：完成後立即再保存一次
                await RunAsync().ConfigureAwait(true);
                break;
            case ComposeSaveOutcome.Retry:
                // 重試固定間隔，不受最長等待影響：組字可能持續一段時間，不能連續立即重試
                _timer.Change(QuietPeriod, Timeout.InfiniteTimeSpan);
                break;
        }
    }

    private async Task<ComposeSaveOutcome> SaveOnceAsync()
    {
        _dirty = false;
        long firstDirtyAt = _firstDirtyAt;
        Task<ComposeSaveOutcome> save = _save();
        _current = save;
        ComposeSaveOutcome outcome;
        try
        {
            outcome = await save.ConfigureAwait(true);
        }
        finally
        {
            _current = null;
        }

        switch (outcome)
        {
            case ComposeSaveOutcome.Stopped:
                Stop();
                break;
            case ComposeSaveOutcome.Retry or ComposeSaveOutcome.Failed when !_dirty:
                // 沒有保存成功：改變仍然算在第一次的時間上，最長等待不因重試而延後
                _dirty = true;
                _firstDirtyAt = firstDirtyAt;
                break;
            case ComposeSaveOutcome.Retry or ComposeSaveOutcome.Failed:
                _firstDirtyAt = firstDirtyAt;
                break;
        }

        return outcome;
    }
}
