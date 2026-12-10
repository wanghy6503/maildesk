using System.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Operations;

/// <summary>
/// 自動標已讀：閱讀區只顯示一個討論串，而且持續顯示達設定的時間時，把它標為已讀。
/// 主視窗的閱讀區與每個獨立閱讀視窗各有一個。
/// </summary>
/// <remarks>
/// <para>
/// 時間到時再確認一次仍顯示同一個討論串、仍有未讀；每次顯示只標一次，顯示期間被標為未讀、
/// 或有新的未讀郵件進入這個討論串，都不再自動標記，直到它不再被顯示。選取改變本身不觸發，
/// 觸發的是閱讀區顯示了一個討論串：主視窗的閱讀窗格關閉、而且閱讀檢視沒有佔據清單的位置時，
/// 閱讀區雖然跟著選取卻沒有顯示在畫面上，不算顯示。批次的來源是自動，不加入復原堆疊。
/// </para>
/// <para>只能在介面執行緒上建立與處置；計時器的回呼會轉回建立時的同步內容。</para>
/// </remarks>
public sealed class AutoMarkRead : IDisposable
{
    private readonly ReadingViewModel _reading;
    private readonly MailOperationService _operations;
    private readonly ISettingsStore _settings;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly WorkspaceContext? _workspace;
    private readonly Action<Exception> _onFailure;
    private readonly AutoMarkRead? _owner;
    private ReadingPreferences _preferences;
    private ITimer? _timer;
    private ThreadId? _shown;
    private bool _done;

    /// <param name="reading">閱讀區；顯示的討論串與未讀狀態都取自它。</param>
    /// <param name="operations">執行標為已讀的服務。</param>
    /// <param name="settings">設定的讀寫；延遲保存在閱讀的區段。</param>
    /// <param name="time">時間來源。</param>
    /// <param name="uiContext">計時器的回呼要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    /// <param name="workspace">
    /// 主視窗的工作脈絡：閱讀窗格關閉而且閱讀檢視沒有佔據清單的位置時，閱讀區不在畫面上。
    /// 獨立閱讀視窗一直顯示它的討論串，傳 <see langword="null"/>。
    /// </param>
    /// <param name="onFailure">標記失敗時呼叫。</param>
    /// <param name="owner">
    /// 延遲的擁有者（主視窗閱讀區的自動標已讀，設定以它改變延遲）：獨立閱讀視窗傳入它，開著的視窗在延遲改變時立即跟著改並重新計時，
    /// 不必重新開啟。省略時這個執行個體自己就是擁有者。
    /// </param>
    public AutoMarkRead(
        ReadingViewModel reading,
        MailOperationService operations,
        ISettingsStore settings,
        TimeProvider time,
        SynchronizationContext uiContext,
        WorkspaceContext? workspace,
        Action<Exception> onFailure,
        AutoMarkRead? owner = null)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(uiContext);
        ArgumentNullException.ThrowIfNull(onFailure);
        _reading = reading;
        _operations = operations;
        _settings = settings;
        _time = time;
        _ui = uiContext;
        _workspace = workspace;
        _onFailure = onFailure;
        _owner = owner;
        _preferences = owner?._preferences ?? settings.Read(ReadingPreferences.SectionName, ReadingPreferences.Default);
        if (_owner is not null)
        {
            _owner.SettingChanged += OnOwnerSettingChanged;
        }

        _reading.ThreadShown += OnThreadShown;
        _reading.Cleared += OnCleared;
        _operations.Completed += OnCompleted;
        if (_workspace is not null)
        {
            _workspace.PropertyChanged += OnWorkspaceChanged;
        }

        // 閱讀區可能在接上之前就已經顯示了討論串（獨立閱讀視窗一建立就開始讀取）
        if (IsShowingThread)
        {
            OnThreadShown(this, EventArgs.Empty);
        }
    }

    /// <summary>設定中可以選的延遲，依顯示的順序。</summary>
    public static IReadOnlyList<AutoMarkReadDelay> Choices { get; } =
        [AutoMarkReadDelay.Immediate, AutoMarkReadDelay.HalfSecond, AutoMarkReadDelay.TwoSeconds, AutoMarkReadDelay.Manual];

    /// <summary>延遲在設定中顯示的名稱。</summary>
    public static string ChoiceName(AutoMarkReadDelay delay) => StringTable.For<MailOperationStrings>()["AutoMarkRead." + delay];

    /// <summary>延遲改變並保存之後引發；跟隨這個執行個體的獨立閱讀視窗以它套用新的延遲。</summary>
    public event EventHandler? SettingChanged;

    /// <summary>自動標已讀的延遲；設為手動就不再自動標記。改變時立即保存，正在計時的顯示依新的延遲重新計時。</summary>
    public AutoMarkReadDelay Setting
    {
        get => _preferences.AutoMarkRead;
        set
        {
            if (_preferences.AutoMarkRead == value)
            {
                return;
            }

            _preferences = _preferences with { AutoMarkRead = value };
            _settings.Write(ReadingPreferences.SectionName, _preferences);
            Restart();
            SettingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>最近一次自動標記；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    public void Dispose()
    {
        if (_owner is not null)
        {
            _owner.SettingChanged -= OnOwnerSettingChanged;
        }

        _reading.ThreadShown -= OnThreadShown;
        _reading.Cleared -= OnCleared;
        _operations.Completed -= OnCompleted;
        if (_workspace is not null)
        {
            _workspace.PropertyChanged -= OnWorkspaceChanged;
        }

        Stop();
    }

    private bool IsOnScreen => _workspace is null || _workspace.IsReadingPaneVisible || _workspace.IsReadingViewOverList;

    private bool IsShowingThread => _reading.Thread is not null && _reading.Items.Count > 0;

    private void OnThreadShown(object? sender, EventArgs e)
    {
        if (_reading.Thread is not { } thread || !IsOnScreen)
        {
            return;
        }

        // 同一個討論串重新讀取（例如同步寫入新郵件）不重新計時，也不讓已經標過的再標一次
        if (_shown == thread)
        {
            return;
        }

        _shown = thread;
        _done = false;
        Start();
    }

    private void OnCleared(object? sender, EventArgs e) => Forget();

    // 擁有者已經保存了新的延遲：這裡只套用，不再寫入設定
    private void OnOwnerSettingChanged(object? sender, EventArgs e)
    {
        _preferences = _preferences with { AutoMarkRead = _owner!.Setting };
        Restart();
    }

    // 閱讀區離開畫面就不再算是顯示中；回到畫面時是新的一次顯示
    private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (IsOnScreen)
        {
            if (_shown is null && IsShowingThread)
            {
                OnThreadShown(this, EventArgs.Empty);
            }
        }
        else if (_shown is not null)
        {
            Forget();
        }
    }

    // 顯示期間使用者把它標為未讀：這一次顯示不再自動標已讀
    private void OnCompleted(object? sender, MailOperationCompleted e)
    {
        if (e.Action == MailActionKind.MarkUnread && _shown is { } thread && e.Threads.Contains(thread))
        {
            _done = true;
            Stop();
        }
    }

    private void Forget()
    {
        _shown = null;
        _done = false;
        Stop();
    }

    // 延遲改變：還沒標記的顯示依新的延遲重新計時
    private void Restart()
    {
        if (!_done && _shown is not null)
        {
            Start();
        }
    }

    private void Start()
    {
        Stop();
        if (_preferences.AutoMarkReadDelay is { } delay)
        {
            _timer = _time.CreateTimer(_ => _ui.Post(_ => Elapsed(), null), null, delay, Timeout.InfiniteTimeSpan);
        }
    }

    private void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void Elapsed()
    {
        Stop();
        if (_done || _shown is not { } thread || _reading.Thread != thread || !_reading.HasUnreadMessages || !IsOnScreen)
        {
            return;
        }

        _done = true;
        CurrentWork = Observe(_operations.AutoMarkReadAsync(thread, CancellationToken.None));
    }

    private async Task Observe(Task work)
    {
        try
        {
            await work;
        }
#pragma warning disable CA1031 // 自動標已讀不得因為失敗而讓應用程式結束；失敗交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }
}
