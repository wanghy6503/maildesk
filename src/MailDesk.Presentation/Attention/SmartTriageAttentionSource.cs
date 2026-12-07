using System.Globalization;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Attention;

/// <summary>
/// 失敗的背景 AI 任務（智慧整理）：今天有郵件處理失敗的帳號各一個可以略過的項目，主要的動作開啟 AI 管理視窗的「智慧整理」分頁。
/// 略過之後，同一天失敗的郵件數增加時（又有新的失敗）再出現；隔天項目消失。
/// </summary>
/// <remarks>
/// 智慧整理只在有新的結果時通知，失敗沒有通知，所以除了結果的通知之外，中心開啟時（<see cref="AttentionService.RefreshRequested"/>）
/// 也重新讀取。只能在介面執行緒上使用；結果的通知會轉到建立時的同步內容。
/// </remarks>
public sealed class SmartTriageAttentionSource : IDisposable
{
    /// <summary>登記項目的來源名稱。</summary>
    public const string Source = "smartTriage";

    /// <summary>項目的種類；實體是帳號識別碼與日期。</summary>
    public const string Kind = "ai.triage.failed";

    private readonly AttentionService _attention;
    private readonly ISmartTriageResults _results;
    private readonly IMailboxDirectory _directory;
    private readonly Action _openSettings;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private readonly Dictionary<string, DateTimeOffset> _firstSeen = new(StringComparer.Ordinal);
    private int _generation;
    private bool _started;
    private bool _disposed;

    /// <param name="attention">登記項目的地方。</param>
    /// <param name="results">智慧整理今天的狀態。</param>
    /// <param name="directory">帳號的名稱。</param>
    /// <param name="openSettings">開啟 AI 管理視窗的智慧整理分頁。</param>
    /// <param name="time">第一次看到失敗的時間。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取失敗時呼叫（已在介面執行緒上）；項目維持原狀。</param>
    public SmartTriageAttentionSource(
        AttentionService attention,
        ISmartTriageResults results,
        IMailboxDirectory directory,
        Action openSettings,
        TimeProvider time,
        SynchronizationContext ui,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(openSettings);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(onFailure);
        _attention = attention;
        _results = results;
        _directory = directory;
        _openSettings = openSettings;
        _time = time;
        _ui = ui;
        _onFailure = onFailure;
    }

    /// <summary>最近一次讀取；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>開始追蹤並讀取一次。只呼叫一次。</summary>
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _results.ResultsChanged += OnResultsChanged;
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
        _results.ResultsChanged -= OnResultsChanged;
        _attention.RefreshRequested -= OnRefreshRequested;
        _attention.Withdraw(Source);
    }

    private void OnResultsChanged(object? sender, SmartTriageResultsChangedEventArgs e) => _ui.Post(_ => Load(), null);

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
            IReadOnlyList<SmartTriageDay> days = await _results.GetTodayAsync(CancellationToken.None);
            MailboxDirectory directory = await _directory.GetAsync(CancellationToken.None);
            if (generation != _generation || _disposed)
            {
                return;
            }

            Dictionary<AccountId, string> names = directory.Accounts.ToDictionary(
                entry => entry.Account.Id,
                entry => string.IsNullOrWhiteSpace(entry.Account.Name) ? entry.Account.Address : entry.Account.Name);
            List<AttentionItem> items = [.. days.Where(day => day.Failed > 0).Select(day => Item(day, names))];
            HashSet<string> keys = new(items.Select(item => item.Key), StringComparer.Ordinal);
            foreach (string gone in _firstSeen.Keys.Where(key => !keys.Contains(key)).ToList())
            {
                _firstSeen.Remove(gone);
            }

            _attention.Replace(Source, items);
        }
#pragma warning disable CA1031 // 讀取失敗時項目維持原狀；交給呼叫端記錄
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onFailure(exception);
        }
    }

    private AttentionItem Item(SmartTriageDay day, Dictionary<AccountId, string> names)
    {
        string entity = day.Account.Value.ToString(CultureInfo.InvariantCulture) + "." + day.Day.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string key = AttentionItem.KeyOf(Kind, entity);
        if (!_firstSeen.TryGetValue(key, out DateTimeOffset since))
        {
            since = _time.GetUtcNow();
            _firstSeen[key] = since;
        }

        string name = names.TryGetValue(day.Account, out string? known) ? known : AttentionStrings.Get("Account.Unknown");
        return new AttentionItem(
            Kind,
            entity,
            AttentionStrings.Format("Triage.Title", name),
            AttentionStrings.Format("Triage.Description", day.Failed),
            since,
            AttentionSeverity.Warning,
            AttentionPriority.Normal,
            AttentionAction.Of(AttentionStrings.Get("Triage.Action"), _openSettings))
        {
            DismissState = day.Failed.ToString(CultureInfo.InvariantCulture),
        };
    }
}
