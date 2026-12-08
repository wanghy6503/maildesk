using MailDesk.Core.Updates;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tray;

namespace MailDesk.Presentation.Updates;

/// <summary>
/// 有新版本時在需要處理中心告知，並負責自動檢查的時機。
/// </summary>
/// <remarks>
/// <para>
/// 自動檢查在啟動後做一次，之後每天一次；在設定中心關閉之後就只剩手動的「檢查更新」。
/// 開關立即生效：執行中關閉時停止每天的檢查（已列出的項目保留到使用者略過或處理），
/// 執行中開啟時立刻檢查一次，之後每天一次。
/// 由備份還原之後的暫停不影響更新：暫停擋的是會寄出或改變郵件的動作，檢查版本不是其中之一。
/// </para>
/// <para>
/// 項目的動作是下載並重新啟動：下載完成之後走應用程式共同的結束流程，
/// 草稿、待寄與背景工作照常收尾，更新在程序結束之後才套用。
/// </para>
/// <para>除了建構式與 <see cref="Dispose"/> 之外只能在介面執行緒上使用。</para>
/// </remarks>
public sealed class UpdateNotice : IDisposable
{
    /// <summary>登記項目的來源名稱。</summary>
    public const string Source = "updates";

    /// <summary>項目的種類。</summary>
    public const string Kind = "update.available";

    /// <summary>項目的實體（更新屬於整個應用程式）。</summary>
    public const string Entity = "application";

    /// <summary>自動檢查的間隔。</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);

    private readonly AttentionService _attention;
    private readonly IUpdateService _updates;
    private readonly UpdatePreferences _preferences;
    private readonly IApplicationShutdown _shutdown;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly CancellationTokenSource _stopping = new();
    private ITimer? _timer;
    private bool _started;
    private bool _disposed;

    /// <param name="attention">登記項目的地方。</param>
    /// <param name="updates">更新服務。</param>
    /// <param name="preferences">自動檢查的偏好；與「關於」頁的開關是同一個執行個體，變更立即生效。</param>
    /// <param name="shutdown">共同的結束流程；套用更新時走它。</param>
    /// <param name="time">自動檢查的計時。</param>
    /// <param name="ui">介面執行緒的同步內容；更新服務在背景執行緒上通知狀態改變。</param>
    public UpdateNotice(
        AttentionService attention,
        IUpdateService updates,
        UpdatePreferences preferences,
        IApplicationShutdown shutdown,
        TimeProvider time,
        SynchronizationContext ui)
    {
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(shutdown);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(ui);
        _attention = attention;
        _updates = updates;
        _preferences = preferences;
        _shutdown = shutdown;
        _time = time;
        _ui = ui;
    }

    /// <summary>開始追蹤更新的狀態與自動檢查的開關，並在開啟自動檢查時立刻檢查一次。只呼叫一次。</summary>
    public void Start()
    {
        if (_disposed || !_updates.IsAvailable)
        {
            return;
        }

        _started = true;
        _updates.StatusChanged += OnStatusChanged;
        _preferences.Changed += OnPreferencesChanged;
        Apply();
        ScheduleAutomaticChecks();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _updates.StatusChanged -= OnStatusChanged;
        _preferences.Changed -= OnPreferencesChanged;
        _timer?.Dispose();
        _stopping.Cancel();
        _stopping.Dispose();
        _attention.Withdraw(Source);
    }

    /// <summary>
    /// 依開關開始或停止自動檢查。開始時立刻檢查一次，不等計時器，之後才是每天一次；
    /// 停止時只取消計時器，已列出的項目保留，手動的「檢查更新」照常可用。
    /// </summary>
    private void ScheduleAutomaticChecks()
    {
        if (_disposed || !_started)
        {
            return;
        }

        if (!_preferences.AutomaticCheck)
        {
            _timer?.Dispose();
            _timer = null;
            return;
        }

        if (_timer is not null)
        {
            return;
        }

        // 關閉之前已經排進介面執行緒的那一次不再檢查
        _timer = _time.CreateTimer(_ => _ui.Post(_ => CheckIfStillScheduled(), null), null, CheckInterval, CheckInterval);
        CheckInBackground();
    }

    private void CheckIfStillScheduled()
    {
        if (_timer is not null)
        {
            CheckInBackground();
        }
    }

    private void OnPreferencesChanged(object? sender, EventArgs e) => ScheduleAutomaticChecks();

    private void CheckInBackground()
    {
        if (_disposed)
        {
            return;
        }

        _ = _updates.CheckAsync(_stopping.Token);
    }

    private void OnStatusChanged(object? sender, EventArgs e) => _ui.Post(_ => Apply(), null);

    private void Apply()
    {
        if (_disposed)
        {
            return;
        }

        UpdateStatus status = _updates.Status;

        // 只有真的可以動手的時候才佔用需要處理中心：檢查中、已經是最新版與失敗都只在「關於」頁呈現
        if (status.State is not (UpdateState.UpdateAvailable or UpdateState.ReadyToApply) || status.AvailableVersion is not { } version)
        {
            _attention.Replace(Source, []);
            return;
        }

        _attention.Replace(
            Source,
            [
                new AttentionItem(
                    Kind,
                    Entity,
                    UpdateStrings.Get("Notice.Title"),
                    UpdateStrings.Format("Notice.Description", version, _updates.CurrentVersion),
                    _time.GetUtcNow(),
                    AttentionSeverity.Warning,
                    AttentionPriority.Normal,
                    new AttentionAction(UpdateStrings.Get("Notice.Action"), DownloadAndRestartAsync))
                {
                    // 這一版被略過之後不再打擾；之後釋出的版本是不同的狀態，會再出現
                    DismissState = version,
                },
            ]);
    }

    /// <summary>下載（已經下載過時直接套用）之後走共同的結束流程重新啟動。</summary>
    private async Task DownloadAndRestartAsync()
    {
        if (_updates.Status.State == UpdateState.UpdateAvailable)
        {
            await _updates.DownloadAsync(_stopping.Token).ConfigureAwait(true);
        }

        if (_updates.ApplyAndRestart())
        {
            _shutdown.BeginExit();
        }
    }
}
