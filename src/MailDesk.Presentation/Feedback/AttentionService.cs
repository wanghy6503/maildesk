using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Feedback;

/// <summary>
/// 需要使用者處理的項目：標題列的數量與需要處理中心的清單。各來源（寄送、待寄匣、提醒、活動、帳號、健康檢查……）
/// 以項目的鍵登記與移除；同一個鍵被多個來源登記只算一次，所有登記它的來源都移除後才不再計算。只能在介面執行緒上呼叫。
/// </summary>
/// <remarks>
/// <para>
/// 來源有兩種登記方式。<see cref="Set"/> 與 <see cref="Replace"/> 提供完整的項目（標題、說明、時間、主要動作、可否略過），
/// 中心依它顯示。<see cref="Add(string, string, Action?)"/> 只登記鍵與「前往」的動作；同一個鍵沒有任何來源提供完整的項目時，
/// 中心以一般的說明顯示它，動作是登記時的前往動作（沒有時是 <see cref="DefaultAction"/>）。
/// </para>
/// <para>
/// 略過：可以略過的項目（<see cref="AttentionItem.DismissState"/>）被略過之後，鍵與當時的狀態保存在設定檔的
/// <see cref="SettingsSection"/> 區段，重新啟動後仍然有效。同一個鍵以不同的狀態再登記時（問題變了）略過失效；
/// 以快照登記的來源（<see cref="Replace"/>）回報問題已經不存在時，它略過的紀錄也一併清除，之後再發生就再出現。
/// 只是撤回登記（<see cref="Remove"/>、<see cref="Withdraw"/>，例如關閉時）不清除略過的紀錄。
/// </para>
/// </remarks>
public sealed class AttentionService : ObservableObject
{
    /// <summary>略過的紀錄所在的設定檔區段。</summary>
    public const string SettingsSection = "attention";

    private readonly StringTable _text = StringTable.For<FeedbackStrings>();
    private readonly ISettingsStore? _settings;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DismissedItem> _dismissed = new(StringComparer.Ordinal);
    private long _sequence;
    private int _count;

    /// <param name="settings">保存略過的紀錄；沒有時略過只在這次執行中有效。</param>
    /// <param name="time">只登記鍵的項目以登記的時間為發生時間；省略時使用系統時間。</param>
    public AttentionService(ISettingsStore? settings = null, TimeProvider? time = null)
    {
        _settings = settings;
        _time = time ?? TimeProvider.System;
        if (settings?.Read(SettingsSection, new AttentionPreferences()).Dismissed is { } saved)
        {
            foreach (DismissedItem item in saved.Where(item => !string.IsNullOrEmpty(item.Key)))
            {
                _dismissed[item.Key] = item;
            }
        }
    }

    /// <summary>中心的清單或任何項目的內容改變之後引發（數量的改變另以屬性變更通知）。</summary>
    public event EventHandler? ItemsChanged;

    /// <summary>
    /// 中心開啟時引發（<see cref="RequestRefresh"/>）：沒有改變通知可以依賴的來源（例如背景 AI 任務的失敗）在這時重新讀取。
    /// </summary>
    public event EventHandler? RefreshRequested;

    /// <summary>目前未略過的不重複項目數。</summary>
    public int Count => _count;

    /// <summary>數量為零時介面不顯示。</summary>
    public bool IsVisible => Count > 0;

    /// <summary>輔助名稱與工具提示的文字。</summary>
    public string Text => _text.Format("AttentionCount", Count);

    /// <summary>只登記鍵、也沒有前往動作的項目在中心使用的動作（例如打開活動明細）；沒有時這種項目的動作不做任何事。</summary>
    public Action? DefaultAction { get; set; }

    /// <summary>非同步的主要動作失敗時呼叫（記錄用）；沒有時忽略。</summary>
    public Action<Exception>? ReportFailure { get; set; }

    /// <summary>
    /// 中心顯示的項目（未略過的），依排序：<see cref="AttentionPriority"/> 小的在前，同一群組內依發生時間由新到舊。
    /// </summary>
    public IReadOnlyList<AttentionItem> Items =>
    [
        .. _entries.Values
            .Where(IsShown)
            .Select(Resolve)
            .OrderBy(item => item.Priority)
            .ThenByDescending(item => item.OccurredAt)
            .ThenBy(item => item.Key, StringComparer.Ordinal),
    ];

    public void Add(string source, string itemId) => Add(source, itemId, show: null);

    /// <summary>只以鍵登記一個項目。</summary>
    /// <param name="source">來源名稱。</param>
    /// <param name="itemId">項目的鍵；不同來源以相同的鍵登記同一個項目。</param>
    /// <param name="show">前往這個項目的動作；沒有時為 <see langword="null"/>。同一個來源再次登記時以新的取代。</param>
    public void Add(string source, string itemId, Action? show)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        Register(source, itemId, new Registration(show, null));
        Changed();
    }

    /// <summary>
    /// 登記（或更新）一個完整的項目。同一個來源以同一個鍵再登記時取代原本的內容；項目被略過而狀態改變時再次出現。
    /// </summary>
    public void Set(string source, AttentionItem item)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(item);
        bool saved = Register(source, item.Key, new Registration(null, item));
        Changed(saved);
    }

    /// <summary>
    /// 以快照取代一個來源的所有項目：不在 <paramref name="items"/> 中的移除，其餘登記或更新。這個來源略過的項目中，
    /// 不在快照、也不在 <paramref name="unresolved"/> 中的視為問題已經解決，略過的紀錄一併清除。
    /// 只在來源確實讀到完整的現況之後呼叫（讀取失敗或還沒有結果時不要呼叫）。
    /// </summary>
    /// <param name="source">來源名稱。</param>
    /// <param name="items">來源目前所有的項目；鍵不可重複。</param>
    /// <param name="unresolved">
    /// 問題仍然存在、只是現在不顯示的鍵（例如連線錯誤還沒有持續到要顯示的時間）；它們略過的紀錄保留。
    /// </param>
    public void Replace(string source, IReadOnlyCollection<AttentionItem> items, IReadOnlyCollection<string>? unresolved = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(items);
        HashSet<string> keys = new(items.Select(item => item.Key), StringComparer.Ordinal);
        foreach (string gone in _entries.Where(entry => entry.Value.Sources.ContainsKey(source) && !keys.Contains(entry.Key)).Select(entry => entry.Key).ToList())
        {
            Unregister(source, gone);
        }

        bool save = false;
        foreach (AttentionItem item in items)
        {
            save |= Register(source, item.Key, new Registration(null, item));
        }

        HashSet<string> keep = new(unresolved ?? [], StringComparer.Ordinal);
        foreach (string resolved in _dismissed.Values.Where(item => item.Source == source && !keys.Contains(item.Key) && !keep.Contains(item.Key)).Select(item => item.Key).ToList())
        {
            _dismissed.Remove(resolved);
            save = true;
        }

        Changed(save);
    }

    /// <summary>撤回一個來源登記的鍵；略過的紀錄不受影響。</summary>
    public void Remove(string source, string itemId)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(itemId);
        if (Unregister(source, itemId))
        {
            Changed();
        }
    }

    /// <summary>撤回一個來源的所有登記（例如來源被釋放時）；略過的紀錄不受影響。</summary>
    public void Withdraw(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        bool any = false;
        foreach (string key in _entries.Where(entry => entry.Value.Sources.ContainsKey(source)).Select(entry => entry.Key).ToList())
        {
            any |= Unregister(source, key);
        }

        if (any)
        {
            Changed();
        }
    }

    /// <summary>
    /// 略過一個項目：在同一個問題再次發生之前不再顯示，也不計入數量。紀錄保存到設定檔；保存失敗時只在這次執行中有效，
    /// 失敗交給 <see cref="ReportFailure"/>。
    /// </summary>
    /// <returns>項目存在而且可以略過時為真。</returns>
    public bool Dismiss(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!_entries.TryGetValue(key, out Entry? entry) || entry.Item is not { CanDismiss: true } item || !IsShown(entry))
        {
            return false;
        }

        _dismissed[key] = new DismissedItem { Key = key, State = item.DismissState!, Source = entry.ItemSource! };
        Changed(save: true);
        return true;
    }

    /// <summary>
    /// 前往最早登記、仍需要處理（未略過）的項目：執行它的主要動作或登記時的前往動作。
    /// </summary>
    /// <returns>
    /// 已前往時為真；沒有任何項目，或最早的項目沒有動作時為假，由呼叫端決定要顯示什麼。
    /// </returns>
    public bool ShowOldest()
    {
        Entry? oldest = _entries.Values.Where(IsShown).MinBy(entry => entry.Sequence);
        if (oldest is null)
        {
            return false;
        }

        if (oldest.Item is { } item)
        {
            Invoke(item.PrimaryAction);
            return true;
        }

        if (oldest.Show is { } show)
        {
            show();
            return true;
        }

        return false;
    }

    /// <summary>要求來源重新讀取（引發 <see cref="RefreshRequested"/>）；結果以之後的登記反映。</summary>
    public void RequestRefresh() => RefreshRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>執行一個主要動作；非同步的失敗交給 <see cref="ReportFailure"/>。</summary>
    public void Invoke(AttentionAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _ = ObserveAsync(action.Invoke);
    }

    private async Task ObserveAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (OperationCanceledException)
        {
            // 應用程式關閉中
        }
#pragma warning disable CA1031 // 前往的失敗不得讓應用程式結束；交給記錄
        catch (Exception exception)
#pragma warning restore CA1031
        {
            ReportFailure?.Invoke(exception);
        }
    }

    /// <summary>登記一個來源的內容；傳回略過的紀錄因狀態改變而被清除（需要保存）。</summary>
    private bool Register(string source, string key, Registration registration)
    {
        if (!_entries.TryGetValue(key, out Entry? entry))
        {
            entry = new Entry(key, ++_sequence, _time.GetUtcNow());
            _entries.Add(key, entry);
        }

        entry.Sources[source] = registration;
        if (registration.Item is { } item && _dismissed.TryGetValue(key, out DismissedItem? dismissed) && dismissed.State != item.DismissState)
        {
            _dismissed.Remove(key);
            return true;
        }

        return false;
    }

    private bool Unregister(string source, string key)
    {
        if (!_entries.TryGetValue(key, out Entry? entry) || !entry.Sources.Remove(source))
        {
            return false;
        }

        if (entry.Sources.Count == 0)
        {
            _entries.Remove(key);
        }

        return true;
    }

    private bool IsShown(Entry entry) =>
        !(_dismissed.TryGetValue(entry.Key, out DismissedItem? dismissed) && entry.Item is { } item && item.DismissState == dismissed.State);

    private AttentionItem Resolve(Entry entry)
    {
        if (entry.Item is { } item)
        {
            return item;
        }

        Action? show = entry.Show ?? DefaultAction;
        return new AttentionItem(
            "item",
            "generic",
            AttentionStrings.Get("Generic.Title"),
            AttentionStrings.Get("Generic.Description"),
            entry.FirstSeen,
            AttentionSeverity.Error,
            AttentionPriority.Normal,
            AttentionAction.Of(AttentionStrings.Get("Generic.Action"), () => show?.Invoke()))
        {
            Key = entry.Key,
        };
    }

    private void Changed(bool save = false)
    {
        if (save)
        {
            Save();
        }

        int count = _entries.Values.Count(IsShown);
        if (count != _count)
        {
            _count = count;
            OnPropertyChanged(nameof(Count));
            OnPropertyChanged(nameof(IsVisible));
            OnPropertyChanged(nameof(Text));
        }

        ItemsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Save()
    {
        if (_settings is null)
        {
            return;
        }

        try
        {
            _settings.Write(SettingsSection, new AttentionPreferences { Dismissed = [.. _dismissed.Values.OrderBy(item => item.Key, StringComparer.Ordinal)] });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 設定檔暫時無法寫入：略過在這次執行中仍然有效
            ReportFailure?.Invoke(exception);
        }
    }

    /// <summary>一個鍵的登記：每個來源各一份，依登記的先後；中心的內容取自第一個提供完整項目的來源。</summary>
    private sealed class Entry(string key, long sequence, DateTimeOffset firstSeen)
    {
        public string Key { get; } = key;

        public long Sequence { get; } = sequence;

        public DateTimeOffset FirstSeen { get; } = firstSeen;

        public OrderedDictionary<string, Registration> Sources { get; } = new(StringComparer.Ordinal);

        public AttentionItem? Item => Sources.Values.Select(registration => registration.Item).FirstOrDefault(item => item is not null);

        public string? ItemSource => Sources.FirstOrDefault(source => source.Value.Item is not null).Key;

        public Action? Show => Sources.Values.Select(registration => registration.Show).FirstOrDefault(show => show is not null);
    }

    private sealed record Registration(Action? Show, AttentionItem? Item);
}

/// <summary>設定檔中需要處理的區段：略過的項目。</summary>
public sealed class AttentionPreferences
{
    /// <summary>略過的項目，依鍵排列。</summary>
    public List<DismissedItem> Dismissed { get; init; } = [];
}

/// <summary>一個略過的項目：鍵、略過當時的狀態與提供它的來源（只有代碼與識別碼，沒有內容）。</summary>
public sealed class DismissedItem
{
    public string Key { get; init; } = string.Empty;

    public string State { get; init; } = string.Empty;

    public string Source { get; init; } = string.Empty;
}
