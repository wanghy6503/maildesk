using MailDesk.Core.Diagnostics;
using MailDesk.Presentation.Diagnostics;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Attention;

/// <summary>
/// 全文索引是否需要重建（例如重建被取消或失敗、補上沒有完成），由快取與帳號資料的管理提供。
/// 需要處理中心只讀它；實作在介面之外，介面以轉接器把實際的狀態接到這裡。
/// </summary>
public interface ISearchIndexRebuildSignal
{
    /// <summary>目前需要重建；可以在任何執行緒上讀取。</summary>
    bool NeedsRebuild { get; }

    /// <summary><see cref="NeedsRebuild"/> 可能改變時引發；可能在任何執行緒上引發，處理常式要立即返回。</summary>
    event EventHandler? Changed;
}

/// <summary>
/// 需要重建的全文索引：需要重建時一個不能略過的項目，主要動作前往設定中心的「重建全文索引」。
/// 與健康檢查的全文索引項目共用同一個鍵，兩者同時登記時只算一次。
/// </summary>
/// <remarks>只能在介面執行緒上使用；狀態的通知會轉到建立時的同步內容。</remarks>
public sealed class SearchIndexAttentionSource : IDisposable
{
    /// <summary>登記項目的來源名稱。</summary>
    public const string Source = "searchIndex";

    /// <summary>項目的種類。</summary>
    public const string Kind = "searchIndex";

    /// <summary>項目的實體（整個設定檔只有一個全文索引）。</summary>
    public const string Entity = "rebuild";

    private readonly AttentionService _attention;
    private readonly ISearchIndexRebuildSignal _signal;
    private readonly Action<string, string?> _openSettings;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private DateTimeOffset? _since;
    private bool _started;
    private bool _disposed;

    /// <param name="attention">登記項目的地方。</param>
    /// <param name="signal">全文索引是否需要重建。</param>
    /// <param name="openSettings">開啟設定中心的頁面與項目。</param>
    /// <param name="time">發生的時間。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    public SearchIndexAttentionSource(
        AttentionService attention,
        ISearchIndexRebuildSignal signal,
        Action<string, string?> openSettings,
        TimeProvider time,
        SynchronizationContext ui)
    {
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(openSettings);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(ui);
        _attention = attention;
        _signal = signal;
        _openSettings = openSettings;
        _time = time;
        _ui = ui;
    }

    /// <summary>開始追蹤並登記目前的狀態。只呼叫一次。</summary>
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _signal.Changed += OnChanged;
        Apply();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _signal.Changed -= OnChanged;
        _attention.Withdraw(Source);
    }

    private void OnChanged(object? sender, EventArgs e) => _ui.Post(_ => Apply(), null);

    private void Apply()
    {
        if (_disposed)
        {
            return;
        }

        if (!_signal.NeedsRebuild)
        {
            _since = null;
            _attention.Replace(Source, []);
            return;
        }

        _since ??= _time.GetUtcNow();
        HealthActionTarget target = HealthActionTargets.For(HealthAction.RebuildSearchIndex)!;
        _attention.Replace(
            Source,
            [
                new AttentionItem(
                    Kind,
                    Entity,
                    AttentionStrings.Get("Index.Title"),
                    AttentionStrings.Get("Index.Description"),
                    _since.Value,
                    AttentionSeverity.Warning,
                    AttentionPriority.Normal,
                    AttentionAction.Of(DiagnosticsText.ActionLabel(HealthAction.RebuildSearchIndex)!, () => _openSettings(target.PageId, target.ItemId))),
            ]);
    }
}
