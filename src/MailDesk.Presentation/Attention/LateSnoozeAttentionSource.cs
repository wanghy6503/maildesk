using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Presentation.Diagnostics;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Attention;

/// <summary>
/// 錯過的稍後處理：睡眠、關機或程式停住而晚於喚回時間才喚回的討論串，每個一個可以略過的告知項目（喚回不需要使用者確認，
/// 項目只說明原定與實際喚回的時間），主要的動作開啟那個討論串。
/// </summary>
/// <remarks>
/// <para>
/// 使用者開啟過那個討論串（喚回的排序被清除）、再次稍後處理，或喚回已超過 <see cref="ShownFor"/> 時項目消失：
/// 只在獨立閱讀視窗開啟時排序不會被清除，所以另以時間為限，告知不會一直留著。略過以喚回的時刻為狀態，之後再一次延遲喚回時再出現。
/// </para>
/// <para>
/// 啟動時讀取一次（延遲喚回在啟動時發生），之後每當稍後處理的狀態改變、或中心開啟時再讀一次（時間到了的項目在那時移除，不另外計時）。
/// 只能在介面執行緒上使用；稍後處理的通知會轉到建立時的同步內容。
/// </para>
/// </remarks>
public sealed class LateSnoozeAttentionSource : IDisposable
{
    /// <summary>登記項目的來源名稱。</summary>
    public const string Source = "snooze";

    /// <summary>項目的種類；實體是討論串的識別碼。</summary>
    public const string Kind = "snooze.late";

    /// <summary>延遲喚回之後，項目留在中心的時間。</summary>
    public static readonly TimeSpan ShownFor = TimeSpan.FromDays(1);

    private readonly AttentionService _attention;
    private readonly ISnoozeService _snooze;
    private readonly Func<ThreadId, Task> _show;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private int _generation;
    private bool _started;
    private bool _disposed;

    /// <param name="attention">登記項目的地方。</param>
    /// <param name="snooze">稍後處理的服務。</param>
    /// <param name="show">開啟討論串。</param>
    /// <param name="time">現在的時間（項目留在中心的期限）與說明中的本機時間。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取失敗時呼叫（已在介面執行緒上）；項目維持原狀。</param>
    public LateSnoozeAttentionSource(
        AttentionService attention,
        ISnoozeService snooze,
        Func<ThreadId, Task> show,
        TimeProvider time,
        SynchronizationContext ui,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(snooze);
        ArgumentNullException.ThrowIfNull(show);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(onFailure);
        _attention = attention;
        _snooze = snooze;
        _show = show;
        _time = time;
        _ui = ui;
        _onFailure = onFailure;
    }

    /// <summary>最近一次讀取；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>開始追蹤稍後處理的改變與中心的開啟，並讀取一次。只呼叫一次。</summary>
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _snooze.Changed += OnSnoozeChanged;
        _attention.RefreshRequested += OnRefreshRequested;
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
            _snooze.Changed -= OnSnoozeChanged;
            _attention.RefreshRequested -= OnRefreshRequested;
        }

        _attention.Withdraw(Source);
    }

    private void OnSnoozeChanged(object? sender, SnoozeChangedEventArgs e) => _ui.Post(_ => Load(), null);

    private void OnRefreshRequested(object? sender, EventArgs e) => Load();

    private void Load()
    {
        if (!_disposed)
        {
            CurrentLoad = LoadAsync(++_generation);
        }
    }

    private async Task LoadAsync(int generation)
    {
        try
        {
            IReadOnlyList<ThreadSnooze> late = await _snooze.ListLateWakesAsync(CancellationToken.None);
            if (generation == _generation && !_disposed)
            {
                DateTimeOffset since = _time.GetUtcNow() - ShownFor;
                _attention.Replace(Source, [.. late.Where(snooze => snooze.WokenAt is { } woken && woken > since).Select(Item)]);
            }
        }
#pragma warning disable CA1031 // 讀取失敗時項目維持原狀；交給呼叫端記錄
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onFailure(exception);
        }
    }

    private AttentionItem Item(ThreadSnooze snooze)
    {
        DateTimeOffset woken = snooze.WokenAt!.Value;
        ThreadId thread = snooze.Thread;
        return new AttentionItem(
            Kind,
            thread.Value.ToString(CultureInfo.InvariantCulture),
            AttentionStrings.Get("Snooze.Late.Title"),
            AttentionStrings.Format("Snooze.Late.Description", DiagnosticsText.LocalTime(snooze.WakeAt, _time), DiagnosticsText.LocalTime(woken, _time)),
            woken,
            AttentionSeverity.Warning,
            AttentionPriority.Normal,
            new AttentionAction(AttentionStrings.Get("Snooze.Late.Action"), () => _show(thread)))
        {
            DismissState = woken.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
        };
    }
}
