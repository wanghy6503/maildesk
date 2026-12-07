using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reminders;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Diagnostics;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Reminders;

/// <summary>
/// 介面所知的有效提醒（等待中與已觸發）：命令的可用性與右鍵選單依它判斷，已觸發而未看過的提醒各登記一個標題列的需要處理，
/// 前往時開啟那個討論串。提醒改變時重新讀取。
/// </summary>
/// <remarks>只能在介面執行緒上使用；提醒的改變通知會轉到建立時的同步內容。</remarks>
public sealed class ReminderBoard : IDisposable
{
    /// <summary>登記需要處理的項目的來源名稱。</summary>
    public const string AttentionSource = "reminders";

    private readonly IReminderService _service;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private readonly AttentionService? _attention;
    private readonly Func<ThreadId, Task>? _show;
    private readonly TimeProvider _time;
    private Dictionary<ThreadId, ThreadReminder> _active = [];
    private int _generation;
    private bool _started;
    private bool _disposed;

    /// <param name="service">提醒的服務。</param>
    /// <param name="uiContext">提醒的改變通知要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取失敗時呼叫。</param>
    /// <param name="attention">標題列的需要處理；沒有時不登記。</param>
    /// <param name="show">前往一個已觸發的提醒的討論串；沒有時需要處理的項目的動作不做任何事。</param>
    /// <param name="time">需要處理的項目中期限的顯示（當地時區）；省略時使用系統時間。</param>
    public ReminderBoard(
        IReminderService service,
        SynchronizationContext uiContext,
        Action<Exception> onFailure,
        AttentionService? attention = null,
        Func<ThreadId, Task>? show = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(uiContext);
        ArgumentNullException.ThrowIfNull(onFailure);
        _service = service;
        _ui = uiContext;
        _onFailure = onFailure;
        _attention = attention;
        _show = show;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>已知的有效提醒改變了；在介面執行緒上引發。</summary>
    public event EventHandler? Changed;

    /// <summary>已知的有效提醒，以討論串為鍵。</summary>
    public IReadOnlyDictionary<ThreadId, ThreadReminder> Active => _active;

    /// <summary>最近一次讀取；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>需要處理的項目的種類；實體是討論串的識別碼。</summary>
    public const string AttentionKind = "reminder";

    /// <summary>需要處理的項目的鍵：每個討論串一個。</summary>
    public static string AttentionItem(ThreadId thread) => Attention.AttentionItem.KeyOf(AttentionKind, thread.Value.ToString(CultureInfo.InvariantCulture));

    /// <summary>討論串已知的有效提醒；沒有時為 <see langword="null"/>。</summary>
    public ThreadReminder? Find(ThreadId thread) => _active.GetValueOrDefault(thread);

    /// <summary>開始追蹤提醒的改變並讀取一次。只呼叫一次。</summary>
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _service.Changed += OnServiceChanged;
        Load();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_started)
        {
            _service.Changed -= OnServiceChanged;
        }
    }

    private void OnServiceChanged(object? sender, ReminderChangedEventArgs e) =>
        _ui.Post(_ =>
        {
            if (!_disposed)
            {
                Load();
            }
        }, null);

    private void Load() => CurrentLoad = LoadAsync(++_generation);

    private async Task LoadAsync(int generation)
    {
        try
        {
            IReadOnlyList<ThreadReminder> active = await _service.ListActiveAsync(CancellationToken.None);
            if (generation == _generation && !_disposed)
            {
                Apply(active);
            }
        }
#pragma warning disable CA1031 // 讀取的失敗只影響可用性與需要處理；交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }

    private void Apply(IReadOnlyList<ThreadReminder> active)
    {
        _active = active.ToDictionary(reminder => reminder.Thread);
        _attention?.Replace(AttentionSource, [.. active.Where(reminder => reminder.NeedsAttention).Select(AttentionItemOf)]);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 已觸發而未看過的提醒：期限過了還沒有收到回覆，主要的動作開啟那個討論串（「已看過」在那裡）。
    /// 期限錯過（關機或睡眠跨過期限）的提醒在啟動或恢復時立即觸發，同樣成為這個項目。
    /// </summary>
    private Attention.AttentionItem AttentionItemOf(ThreadReminder reminder)
    {
        ThreadId thread = reminder.Thread;
        return new Attention.AttentionItem(
            AttentionKind,
            thread.Value.ToString(CultureInfo.InvariantCulture),
            AttentionStrings.Get("Reminder.Title"),
            AttentionStrings.Format("Reminder.Description", DiagnosticsText.LocalTime(reminder.DueAt, _time)),
            reminder.FiredAt ?? reminder.DueAt,
            AttentionSeverity.Warning,
            AttentionPriority.Normal,
            AttentionAction.Of(AttentionStrings.Get("Reminder.Action"), () =>
            {
                if (_show is { } show)
                {
                    Observe(show(thread));
                }
            }));
    }

    private void Observe(Task work) => _ = ObserveAsync(work);

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work;
        }
#pragma warning disable CA1031 // 前往的失敗不讓應用程式結束；交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }
}
