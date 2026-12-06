using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reminders;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Reading;

namespace MailDesk.Presentation.Reminders;

/// <summary>
/// 閱讀區上方的提醒通知：顯示中的討論串有等待中的提醒時說明期限，已觸發時說明到期限還沒有回覆；
/// 提供「已看過」（已觸發而未看過時）與「取消提醒」，兩者是不同的動作。
/// </summary>
/// <remarks>
/// <para>
/// 已觸發的討論串在收件匣中以觸發時刻排序，直到使用者開啟它。閱讀區顯示過這種討論串、接著改為顯示別的討論串或不再顯示時，
/// 清除它的排序：在顯示的當下就清除會讓正在閱讀的列在清單中移走。需要處理不因開啟而清除，要按「已看過」。
/// </para>
/// <para>只能在介面執行緒上呼叫；提醒的改變通知會轉到建立時的同步內容。</para>
/// </remarks>
public sealed class ReminderNoticeViewModel : ObservableObject, IDisposable
{
    private readonly ReadingViewModel _reading;
    private readonly IReminderService _service;
    private readonly ReminderCommands _commands;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = ReminderStrings.Table;
    private ThreadId? _shown;
    private ThreadReminder? _reminder;
    private int _generation;
    private bool _active;
    private bool _disposed;

    /// <param name="reading">閱讀區；顯示中的討論串取自它。</param>
    /// <param name="service">提醒的服務。</param>
    /// <param name="commands">已看過與取消提醒（含短暫通知）。</param>
    /// <param name="time">本機時區（說明中的時間）。</param>
    /// <param name="uiContext">提醒的改變通知要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取或寫入失敗時呼叫。</param>
    public ReminderNoticeViewModel(
        ReadingViewModel reading,
        IReminderService service,
        ReminderCommands commands,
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
        MarkSeenCommand = new AsyncRelayCommand(MarkSeenAsync, () => CanMarkSeen);
        CancelCommand = new AsyncRelayCommand(CancelAsync, () => CanCancel);
    }

    /// <summary>顯示中的討論串有有效的提醒。</summary>
    public bool HasNotice => Message is not null;

    /// <summary>說明；沒有通知時為 <see langword="null"/>。</summary>
    public string? Message => _reminder switch
    {
        { State: ReminderState.Pending } pending => _text.Format("Notice.Pending", Format(pending.DueAt)),
        { State: ReminderState.Fired } fired => _text.Format("Notice.Fired", Format(fired.DueAt)),
        _ => null,
    };

    /// <summary>可以按「已看過」：提醒已觸發而未看過。</summary>
    public bool CanMarkSeen => _reminder is { NeedsAttention: true };

    /// <summary>可以取消提醒：提醒等待中或已觸發。</summary>
    public bool CanCancel => _reminder is { IsActive: true };

    /// <summary>已觸發而未看過：通知以需要注意的樣式顯示。</summary>
    public bool IsDue => _reminder is { NeedsAttention: true };

    public string MarkSeenLabel => _text["Notice.Seen"];

    public string CancelLabel => _text["Notice.Cancel"];

    /// <summary>通知的補充說明：提醒只存在這台電腦。</summary>
    public string HelpText => _text["Nav.Help"];

    /// <summary>顯示中的討論串的有效提醒；沒有時為 <see langword="null"/>。</summary>
    public ThreadReminder? Reminder => _reminder;

    /// <summary>最近一次讀取；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>已看過（與命令相同的短暫通知）。</summary>
    public IAsyncRelayCommand MarkSeenCommand { get; }

    /// <summary>取消提醒（與命令相同的短暫通知）。</summary>
    public IAsyncRelayCommand CancelCommand { get; }

    /// <summary>開始追蹤閱讀區與提醒的改變。只呼叫一次。</summary>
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

        // 離開一個已觸發而還以觸發時刻排序的討論串：使用者已經開啟過它
        if (_reminder is { OrderedAt: not null } left)
        {
            Observe(_service.ClearOrderAsync(left.Thread, CancellationToken.None));
        }

        _shown = thread;
        Apply(null);
        Load();
    }

    private void OnServiceChanged(object? sender, ReminderChangedEventArgs e) =>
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
            ThreadReminder? reminder = await _service.GetAsync(thread, CancellationToken.None);
            if (generation == _generation && !_disposed)
            {
                Apply(reminder);
            }
        }
#pragma warning disable CA1031 // 讀取的失敗只影響這個通知；交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }

    private void Apply(ThreadReminder? reminder)
    {
        _reminder = reminder;
        OnPropertyChanged(nameof(Reminder));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasNotice));
        OnPropertyChanged(nameof(CanMarkSeen));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(IsDue));
        MarkSeenCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private Task MarkSeenAsync() =>
        _reminder is { NeedsAttention: true } reminder ? _commands.MarkSeenAsync([reminder.Thread]) : Task.CompletedTask;

    private Task CancelAsync() =>
        _reminder is { IsActive: true } reminder ? _commands.CancelAsync([reminder.Thread]) : Task.CompletedTask;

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
