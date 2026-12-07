using MailDesk.Core.Mailbox;
using MailDesk.Core.Notifications;
using MailDesk.Core.Restore;

namespace MailDesk.Presentation.Notifications;

/// <summary>新郵件通知的協調者需要的服務。</summary>
/// <param name="Watch">新到達的郵件、郵件的變動與事實的來源。</param>
/// <param name="Presenter">系統通知的呈現。</param>
/// <param name="Settings">使用者的設定。</param>
/// <param name="Conversion">主旨與摘要的台灣繁體顯示的轉換。</param>
/// <param name="Actions">通知上的動作。</param>
/// <param name="RestoreHold">還原後的暫停；沒有時（不會由還原建立的環境）視為沒有暫停。</param>
/// <param name="IsSuppressed">
/// 這次執行完全不顯示通知：以範例資料執行，或以無人值守啟動。為真時協調者仍然建立，但不顯示任何通知。
/// </param>
/// <param name="TimeProvider">等待規則處理的計時器的來源。</param>
/// <param name="UiContext">呈現與動作要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
/// <param name="OnFailure">背景的讀取、呈現或動作失敗時呼叫；通知不是錯誤的唯一入口，由呼叫端決定怎麼回報。</param>
public sealed record NewMailNotifierServices(
    INewMailWatch Watch,
    INotificationPresenter Presenter,
    INotificationSettings Settings,
    INotificationTextConversion Conversion,
    NotificationActionRunner Actions,
    IRestoreHold? RestoreHold,
    bool IsSuppressed,
    TimeProvider TimeProvider,
    SynchronizationContext UiContext,
    Action<Exception> OnFailure);

/// <summary>
/// 新郵件通知的協調者，整個應用程式一個：訂閱新到達的郵件，等一秒讓規則先處理，依政策顯示通知；
/// 郵件被讀取、移出收件匣或刪除時移除它的通知；結束時移除 MailDesk 在通知中心的所有通知。
/// </summary>
/// <remarks>
/// <para>
/// 只通知訂閱期間（<see cref="Start"/> 之後）到達的郵件，所以「本次執行開始之後才到達」是結構上成立的，
/// 不需要另外比對時間。
/// </para>
/// <para>
/// <see cref="Start"/> 與 <see cref="Dispose"/> 在介面執行緒上呼叫；其餘的工作在背景進行，
/// 呈現與動作都轉回建立時指定的同步內容。
/// </para>
/// </remarks>
public sealed class NewMailNotifier : IDisposable
{
    private readonly NewMailNotifierServices _services;
    private readonly Lock _gate = new();
    private readonly HashSet<MessageId> _pending = [];
    private readonly Dictionary<string, NewMailNotification> _shown = [];
    private readonly CancellationTokenSource _lifetime = new();
    private IDisposable? _holdSubscription;
    private ITimer? _timer;
    private bool _started;
    private bool _recheckRunning;
    private bool _recheckAgain;
    private bool _disposed;

    /// <param name="services">需要的服務。</param>
    public NewMailNotifier(NewMailNotifierServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(services.Watch);
        ArgumentNullException.ThrowIfNull(services.Presenter);
        ArgumentNullException.ThrowIfNull(services.Settings);
        ArgumentNullException.ThrowIfNull(services.Conversion);
        ArgumentNullException.ThrowIfNull(services.Actions);
        ArgumentNullException.ThrowIfNull(services.TimeProvider);
        ArgumentNullException.ThrowIfNull(services.UiContext);
        ArgumentNullException.ThrowIfNull(services.OnFailure);
        _services = services;
    }

    /// <summary>目前顯示中的通知的識別字，依顯示的順序；供測試與診斷使用。</summary>
    public IReadOnlyList<string> Shown
    {
        get
        {
            lock (_gate)
            {
                return [.. _shown.Keys];
            }
        }
    }

    /// <summary>開始訂閱。重複呼叫不做任何事。</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            return;
        }

        _started = true;
        _services.Watch.Arrived += OnArrived;
        _services.Watch.Changed += OnChanged;
        _services.Presenter.Activated += OnActivated;

        // 還原後的暫停解除時不補發暫停期間到達的郵件：那些郵件使用者已經可以在清單中看到
        _holdSubscription = _services.RestoreHold?.Subscribe(_ => { });
    }

    /// <summary>停止訂閱並移除 MailDesk 在通知中心的所有通知（應用程式結束時）。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_started)
        {
            _services.Watch.Arrived -= OnArrived;
            _services.Watch.Changed -= OnChanged;
            _services.Presenter.Activated -= OnActivated;
        }

        _holdSubscription?.Dispose();
        _lifetime.Cancel();
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            _shown.Clear();
        }

        _services.Presenter.RemoveAll();
        _lifetime.Dispose();
    }

    private void OnArrived(object? sender, NewMailArrivedEventArgs e)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            foreach (MessageId message in e.Messages)
            {
                _pending.Add(message);
            }

            // 第一封到達時開始計時；這段時間內到達的郵件一起處理
            _timer ??= _services.TimeProvider.CreateTimer(
                _ => Run(ShowPendingAsync),
                null,
                NewMailNotificationPolicy.ArrivalDelay,
                Timeout.InfiniteTimeSpan);
        }
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_disposed || _shown.Count == 0)
            {
                return;
            }

            if (_recheckRunning)
            {
                _recheckAgain = true;
                return;
            }

            _recheckRunning = true;
        }

        Run(RecheckAsync);
    }

    private async Task ShowPendingAsync()
    {
        MessageId[] batch;
        lock (_gate)
        {
            batch = [.. _pending];
            _pending.Clear();
            _timer?.Dispose();
            _timer = null;
        }

        if (batch.Length == 0)
        {
            return;
        }

        IReadOnlyList<NewMailFacts> facts = await _services.Watch.ReadAsync(batch, _lifetime.Token);
        var conditions = new NotificationConditions(
            _services.Settings.Current,
            _services.RestoreHold?.IsHeld ?? false,
            _services.IsSuppressed);
        IReadOnlyList<NewMailNotification> notifications =
            NewMailNotificationPolicy.Decide(facts, conditions, _services.Conversion);
        if (notifications.Count == 0)
        {
            return;
        }

        Post(() =>
        {
            foreach (NewMailNotification notification in notifications)
            {
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    _shown[notification.Tag] = notification;
                }

                _services.Presenter.Show(notification);
            }
        });
    }

    private async Task RecheckAsync()
    {
        try
        {
            while (true)
            {
                NewMailNotification[] shown;
                lock (_gate)
                {
                    shown = [.. _shown.Values];
                }

                if (shown.Length > 0)
                {
                    MessageId[] messages = [.. shown.SelectMany(notification => notification.Messages).Distinct()];
                    IReadOnlyList<NewMailFacts> facts = await _services.Watch.ReadAsync(messages, _lifetime.Token);
                    HashSet<MessageId> alive =
                    [
                        .. facts.Where(NewMailNotificationPolicy.StillShown).Select(message => message.Message),
                    ];

                    // 單封的通知在它的郵件不再符合時移除；合併的通知在其中的郵件都不再符合時移除
                    string[] gone = [.. shown.Where(n => !n.Messages.Any(alive.Contains)).Select(n => n.Tag)];
                    if (gone.Length > 0)
                    {
                        Post(() => RemoveShown(gone));
                    }
                }

                lock (_gate)
                {
                    if (!_recheckAgain || _disposed)
                    {
                        _recheckRunning = false;
                        _recheckAgain = false;
                        return;
                    }

                    _recheckAgain = false;
                }
            }
        }
        catch
        {
            lock (_gate)
            {
                _recheckRunning = false;
                _recheckAgain = false;
            }

            throw;
        }
    }

    private void OnActivated(object? sender, NotificationActivatedEventArgs e)
    {
        NewMailNotification? notification;
        lock (_gate)
        {
            if (_disposed || !_shown.TryGetValue(e.Tag, out notification))
            {
                return;
            }
        }

        // 使用者已經處理了這則通知：先讓它消失，動作的結果由活動與清單說明
        RemoveShown([e.Tag]);
        Run(() => RunActionAsync(notification, e.Action));
    }

    private async Task RunActionAsync(NewMailNotification notification, string action)
    {
        bool inInbox = false;
        if (!notification.IsMerged && action == NotificationActions.Open)
        {
            IReadOnlyList<NewMailFacts> facts = await _services.Watch.ReadAsync(notification.Messages, _lifetime.Token);
            inInbox = facts.Count > 0 && facts[0].IsInInbox;
        }

        await _services.Actions.RunAsync(notification, action, inInbox, _lifetime.Token);
    }

    private void RemoveShown(IReadOnlyList<string> tags)
    {
        foreach (string tag in tags)
        {
            lock (_gate)
            {
                if (!_shown.Remove(tag))
                {
                    continue;
                }
            }

            _services.Presenter.Remove(tag);
        }
    }

    /// <summary>把工作轉到介面執行緒；協調者已經處置時不再執行。</summary>
    private void Post(Action work) => _services.UiContext.Post(
        _ =>
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                work();
            }
#pragma warning disable CA1031 // 通知的失敗不應讓介面執行緒上的其他工作中斷；由呼叫端決定怎麼回報
            catch (Exception exception)
#pragma warning restore CA1031
            {
                _services.OnFailure(exception);
            }
        },
        null);

    /// <summary>在背景執行一段工作；取消不算失敗，其他失敗交給呼叫端回報。</summary>
    private void Run(Func<Task> work) => _ = RunAsync(work);

    private async Task RunAsync(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 結束中：不是錯誤
        }
#pragma warning disable CA1031 // 背景的通知工作失敗不應讓程序結束；由呼叫端決定怎麼回報
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.OnFailure(exception);
        }
    }
}
