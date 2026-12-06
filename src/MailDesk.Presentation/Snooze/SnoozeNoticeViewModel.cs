using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Reading;

namespace MailDesk.Presentation.Snooze;

/// <summary>
/// 閱讀區上方的稍後處理通知：顯示中的討論串稍後處理中時說明喚回時間並提供「取消稍後處理」；
/// 已喚回而使用者還沒開啟過的，延遲喚回與收到回覆的提早喚回另外說明。
/// </summary>
/// <remarks>
/// <para>
/// 已喚回的討論串在收件匣中以喚回時刻排序，直到使用者開啟它。閱讀區顯示過這種討論串、接著改為顯示別的討論串或不再顯示時，
/// 清除它的喚回排序：在顯示的當下就清除會讓正在閱讀的列在清單中移走，下一個與上一個討論串的位置也跟著跳開。
/// </para>
/// <para>只能在介面執行緒上呼叫；稍後處理的改變通知會轉到建立時的同步內容。</para>
/// </remarks>
public sealed class SnoozeNoticeViewModel : ObservableObject, IDisposable
{
    private readonly ReadingViewModel _reading;
    private readonly ISnoozeService _service;
    private readonly SnoozeCommands _commands;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = SnoozeStrings.Table;
    private ThreadId? _shown;
    private ThreadSnooze? _snooze;
    private int _generation;
    private bool _active;
    private bool _disposed;

    /// <param name="reading">閱讀區；顯示中的討論串取自它。</param>
    /// <param name="service">稍後處理的服務。</param>
    /// <param name="commands">取消稍後處理（含短暫通知與復原），也從這裡得知閱讀區讀到的狀態。</param>
    /// <param name="time">本機時區（說明中的時間）。</param>
    /// <param name="uiContext">稍後處理的改變通知要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取或寫入失敗時呼叫。</param>
    public SnoozeNoticeViewModel(
        ReadingViewModel reading,
        ISnoozeService service,
        SnoozeCommands commands,
        TimeProvider time,
        SynchronizationContext uiContext,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(uiContext);
        ArgumentNullException.ThrowIfNull(onFailure);
        _reading = reading;
        _service = service;
        _commands = commands;
        _time = time;
        _ui = uiContext;
        _onFailure = onFailure;
        UnsnoozeCommand = new AsyncRelayCommand(UnsnoozeAsync, () => _snooze is { IsSnoozed: true });
    }

    /// <summary>顯示中的討論串有要說明的稍後處理狀態。</summary>
    public bool HasNotice => Message is not null;

    /// <summary>說明；沒有通知時為 <see langword="null"/>。</summary>
    public string? Message => _snooze switch
    {
        { IsSnoozed: true } snoozed => _text.Format("Notice.Snoozed", Format(snoozed.WakeAt)),
        { OrderedAt: not null, WakeReason: SnoozeWakeReason.Late } late => _text.Format("Notice.Late", Format(late.WakeAt)),
        { OrderedAt: not null, WakeReason: SnoozeWakeReason.Reply } => _text["Notice.Reply"],
        _ => null,
    };

    /// <summary>可以取消稍後處理（討論串稍後處理中）。</summary>
    public bool CanUnsnooze => _snooze is { IsSnoozed: true };

    public string UnsnoozeLabel => _text["Notice.Unsnooze"];

    /// <summary>通知的補充說明：稍後處理只存在這台電腦。</summary>
    public string HelpText => _text["Nav.Help"];

    /// <summary>顯示中的討論串的稍後處理紀錄；沒有時為 <see langword="null"/>。</summary>
    public ThreadSnooze? Snooze => _snooze;

    /// <summary>最近一次讀取；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>取消顯示中的討論串的稍後處理（與命令相同的短暫通知與復原）。</summary>
    public IAsyncRelayCommand UnsnoozeCommand { get; }

    /// <summary>開始追蹤閱讀區與稍後處理的改變。只呼叫一次。</summary>
    public void Activate()
    {
        if (_active || _disposed)
        {
            return;
        }

        _active = true;
        _reading.ThreadShown += OnReadingChanged;
        _reading.Cleared += OnReadingChanged;
        _service.Changed += OnServiceChanged;
        OnReadingChanged(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_active)
        {
            _reading.ThreadShown -= OnReadingChanged;
            _reading.Cleared -= OnReadingChanged;
            _service.Changed -= OnServiceChanged;
        }
    }

    private void OnReadingChanged(object? sender, EventArgs e)
    {
        ThreadId? thread = _reading.State == ReadingState.Thread ? _reading.Thread : null;
        if (thread == _shown)
        {
            return;
        }

        // 離開一個已喚回而還以喚回時刻排序的討論串：使用者已經開啟過它
        if (_snooze is { OrderedAt: not null } left)
        {
            Observe(_service.ClearWakeOrderAsync(left.Thread, CancellationToken.None));
        }

        _shown = thread;
        Apply(null);
        Load();
    }

    private void OnServiceChanged(object? sender, SnoozeChangedEventArgs e) =>
        _ui.Post(_ =>
        {
            if (!_disposed && _shown is { } shown && e.Threads.Contains(shown))
            {
                Load();
            }
        }, null);

    private void Load()
    {
        int generation = ++_generation;
        if (_shown is not { } thread)
        {
            CurrentLoad = Task.CompletedTask;
            return;
        }

        CurrentLoad = LoadAsync(thread, generation);
    }

    private async Task LoadAsync(ThreadId thread, int generation)
    {
        try
        {
            ThreadSnooze? snooze = await _service.GetAsync(thread, CancellationToken.None);
            if (generation == _generation && !_disposed)
            {
                Apply(snooze);
            }
        }
#pragma warning disable CA1031 // 讀取的失敗只影響這個通知；交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }

    private void Apply(ThreadSnooze? snooze)
    {
        _snooze = snooze;
        _commands.SetDisplayed(_shown, snooze);
        OnPropertyChanged(nameof(Snooze));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasNotice));
        OnPropertyChanged(nameof(CanUnsnooze));
        UnsnoozeCommand.NotifyCanExecuteChanged();
    }

    private Task UnsnoozeAsync() =>
        _snooze is { IsSnoozed: true } snoozed ? _commands.UnsnoozeAsync([snoozed.Thread]) : Task.CompletedTask;

    private string Format(DateTimeOffset time) =>
        TimeZoneInfo.ConvertTime(time, _time.LocalTimeZone).DateTime.ToString("g", CultureInfo.CurrentCulture);

    private void Observe(Task work) => _ = ObserveAsync(work);

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work;
        }
#pragma warning disable CA1031 // 背景寫入的失敗交給呼叫端回報，不讓應用程式結束
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }
}
