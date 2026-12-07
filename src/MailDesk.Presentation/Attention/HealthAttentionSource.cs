using MailDesk.Core.Diagnostics;
using MailDesk.Presentation.Diagnostics;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Attention;

/// <summary>
/// 最近一次健康檢查的警告與錯誤：瀏覽器元件、郵件資料庫、磁碟空間各一個項目（警告可以略過），全文索引需要重建時與
/// <see cref="SearchIndexAttentionSource"/> 共用同一個鍵。帳號與設定檔的部分不在這裡：帳號的狀態由
/// <see cref="AccountAttentionSource"/> 即時提供，改用預設值的設定檔由 <see cref="SettingsRecoveryAttention"/> 提供，
/// 同一個問題因此只出現一次。主要的動作前往設定中心中能處理它的頁面；健康檢查沒有建議的動作時前往「診斷」頁。
/// </summary>
/// <remarks>
/// 同一個問題在下一次檢查仍然存在時是同一個項目（發生時間維持第一次發現的時間）；檢查的結果變成正常時項目消失。
/// 還沒有任何檢查完成之前不登記任何東西，略過的紀錄因此不會在啟動時被當成已經解決。
/// 只能在介面執行緒上使用；檢查完成的通知會轉到建立時的同步內容。
/// </remarks>
public sealed class HealthAttentionSource : IDisposable
{
    /// <summary>登記項目的來源名稱。</summary>
    public const string Source = "health";

    /// <summary>健康檢查項目的種類；實體是檢查的部分（例如 <c>Disk</c>）。</summary>
    public const string Kind = "health";

    private readonly AttentionService _attention;
    private readonly IHealthCheckResults _results;
    private readonly Action<string, string?> _openSettings;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly Dictionary<string, (HealthFinding Finding, DateTimeOffset Since)> _seen = new(StringComparer.Ordinal);
    private bool _started;
    private bool _disposed;

    /// <param name="attention">登記項目的地方。</param>
    /// <param name="results">最近一次健康檢查的結果。</param>
    /// <param name="openSettings">開啟設定中心的頁面與項目。</param>
    /// <param name="time">日期的顯示（當地時區）。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    public HealthAttentionSource(
        AttentionService attention,
        IHealthCheckResults results,
        Action<string, string?> openSettings,
        TimeProvider time,
        SynchronizationContext ui)
    {
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(openSettings);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(ui);
        _attention = attention;
        _results = results;
        _openSettings = openSettings;
        _time = time;
        _ui = ui;
    }

    /// <summary>開始追蹤檢查的結果並登記目前的結果。只呼叫一次。</summary>
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _results.Changed += OnChanged;
        Apply();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _results.Changed -= OnChanged;
        _attention.Withdraw(Source);
    }

    private void OnChanged(object? sender, EventArgs e) => _ui.Post(_ => Apply(), null);

    private void Apply()
    {
        if (_disposed || _results.Latest is not { } report)
        {
            return;
        }

        List<AttentionItem> items = [];
        foreach (HealthCheckItem item in report.Items.Where(item => item.Status != HealthStatus.Ok))
        {
            if (Map(item, report) is { } mapped)
            {
                items.Add(mapped);
            }
        }

        HashSet<string> keys = new(items.Select(item => item.Key), StringComparer.Ordinal);
        foreach (string gone in _seen.Keys.Where(key => !keys.Contains(key)).ToList())
        {
            _seen.Remove(gone);
        }

        _attention.Replace(Source, items);
    }

    private AttentionItem? Map(HealthCheckItem item, HealthCheckReport report)
    {
        bool searchIndex = item.Area == HealthCheckArea.SearchIndex;
        if (item.Area is HealthCheckArea.Account or HealthCheckArea.Settings
            || (searchIndex && item.Finding != HealthFinding.SearchIndexNeedsRebuild))
        {
            return null;
        }

        string kind = searchIndex ? SearchIndexAttentionSource.Kind : Kind;
        string entity = searchIndex ? SearchIndexAttentionSource.Entity : item.Area.ToString();
        string key = AttentionItem.KeyOf(kind, entity);
        DateTimeOffset since = _seen.TryGetValue(key, out var seen) && seen.Finding == item.Finding ? seen.Since : report.CompletedAt;
        _seen[key] = (item.Finding, since);

        HealthActionTarget target = HealthActionTargets.For(item.Action)
            ?? new HealthActionTarget(DiagnosticsSettingsPages.PageId, DiagnosticsSettingsPages.HealthCheckItem);
        string label = DiagnosticsText.ActionLabel(item.Action) ?? AttentionStrings.Get("Health.Action");
        return new AttentionItem(
            kind,
            entity,
            DiagnosticsText.Title(item),
            DiagnosticsText.Description(item, report.Depth, _time),
            since,
            item.Status == HealthStatus.Error ? AttentionSeverity.Error : AttentionSeverity.Warning,
            AttentionPriority.Normal,
            AttentionAction.Of(label, () => _openSettings(target.PageId, target.ItemId)))
        {
            // 警告可以略過，錯誤不行；全文索引與它專屬的來源共用一個鍵，兩邊一致地不能略過
            DismissState = item.Status == HealthStatus.Warning && !searchIndex ? item.Finding.ToString() : null,
        };
    }
}
