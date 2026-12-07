using MailDesk.Core.Restore;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Restore;

namespace MailDesk.Presentation.Attention;

/// <summary>
/// 還原後的暫停：由備份還原的設定檔在使用者恢復之前是一個不能略過的項目，排在最前面（恢復之前同步、規則與寄送都不執行）。
/// 主要的動作開啟設定中心的還原核對頁；使用者恢復之後項目消失。
/// </summary>
/// <remarks>只能在介面執行緒上使用；暫停的通知會轉到建立時的同步內容。</remarks>
public sealed class RestoreHoldAttentionSource : IDisposable
{
    /// <summary>登記項目的來源名稱。</summary>
    public const string Source = "restoreHold";

    /// <summary>項目的種類。</summary>
    public const string Kind = "restore.hold";

    /// <summary>項目的實體（暫停屬於整個設定檔）。</summary>
    public const string Entity = "profile";

    private readonly AttentionService _attention;
    private readonly IRestoreHold _hold;
    private readonly Action<string, string?> _openSettings;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private IDisposable? _subscription;
    private bool _disposed;

    /// <param name="attention">登記項目的地方。</param>
    /// <param name="hold">還原後的暫停。</param>
    /// <param name="openSettings">開啟設定中心的頁面與項目。</param>
    /// <param name="time">還原的時間不明時的發生時間與日期的顯示。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    public RestoreHoldAttentionSource(
        AttentionService attention,
        IRestoreHold hold,
        Action<string, string?> openSettings,
        TimeProvider time,
        SynchronizationContext ui)
    {
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(hold);
        ArgumentNullException.ThrowIfNull(openSettings);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(ui);
        _attention = attention;
        _hold = hold;
        _openSettings = openSettings;
        _time = time;
        _ui = ui;
    }

    /// <summary>開始追蹤暫停並登記目前的狀態。只呼叫一次。</summary>
    public void Start()
    {
        if (_subscription is not null || _disposed)
        {
            return;
        }

        _subscription = _hold.Subscribe(_ => _ui.Post(_ => Apply(), null));
        Apply();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _subscription?.Dispose();
        _attention.Withdraw(Source);
    }

    private void Apply()
    {
        if (_disposed)
        {
            return;
        }

        RestoreHoldState state = _hold.State;
        if (!state.IsHeld)
        {
            _attention.Replace(Source, []);
            return;
        }

        string description = state.Origin is { } origin
            ? AttentionStrings.Format("Restore.Description", Diagnostics.DiagnosticsText.LocalTime(origin.BackupCreatedAt, _time))
            : AttentionStrings.Get("Restore.DescriptionUnknown");
        _attention.Replace(
            Source,
            [
                new AttentionItem(
                    Kind,
                    Entity,
                    AttentionStrings.Get("Restore.Title"),
                    description,
                    state.RestoredAt ?? _time.GetUtcNow(),
                    AttentionSeverity.Error,
                    AttentionPriority.DataAtRisk,
                    AttentionAction.Of(AttentionStrings.Get("Restore.Action"), () => _openSettings(RestoreReviewPageViewModel.PageId, null))),
            ]);
    }
}
