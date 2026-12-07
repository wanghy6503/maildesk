using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Diagnostics;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Attention;

/// <summary>
/// 需要處理中心：標題列的數量按下時開啟的清單。每一列顯示標題、說明、發生的時間、主要的動作與（可以略過時）「略過」；
/// 「處理最早的項目」保留原本只前往最早項目的快速路徑。
/// </summary>
/// <remarks>
/// 只依 <see cref="AttentionService"/>：清單、排序與數量都取自它，略過也由它保存。執行任何動作之前先關閉中心，
/// 動作因此可以把焦點移到別的地方（例如待寄匣的清單）。只能在介面執行緒上使用。
/// </remarks>
public sealed class AttentionCenterViewModel : ObservableObject, IDisposable
{
    private readonly AttentionService _attention;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, AttentionRowViewModel> _rowsByKey = new(StringComparer.Ordinal);
    private bool _isOpen;
    private bool _disposed;

    public AttentionCenterViewModel(AttentionService attention, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(time);
        _attention = attention;
        _time = time;
        ShowOldestCommand = new RelayCommand(ShowOldest);
        _attention.ItemsChanged += OnItemsChanged;
        Rebuild();
    }

    /// <summary>「需要處理」。</summary>
    public string Title { get; } = AttentionStrings.Get("Center.Title");

    /// <summary>清單的輔助名稱。</summary>
    public string ListName { get; } = AttentionStrings.Get("Center.List");

    /// <summary>沒有任何項目時的說明。</summary>
    public string EmptyText { get; } = AttentionStrings.Get("Center.Empty");

    /// <summary>「處理最早的項目」。</summary>
    public string ShowOldestLabel { get; } = AttentionStrings.Get("Center.ShowOldest");

    /// <summary>依排序的每一列：可能遺失資料或重複寄送的最前，其次是帳號無法同步，其餘依發生時間由新到舊。</summary>
    public ObservableCollection<AttentionRowViewModel> Rows { get; } = [];

    /// <summary>沒有任何項目。</summary>
    public bool IsEmpty => Rows.Count == 0;

    /// <summary>中心是否開啟；開啟時要求來源重新讀取。飛出視窗與它雙向繫結。</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (SetProperty(ref _isOpen, value) && value)
            {
                _attention.RequestRefresh();
            }
        }
    }

    /// <summary>關閉中心並前往最早登記的項目。</summary>
    public IRelayCommand ShowOldestCommand { get; }

    /// <summary>開啟或關閉中心（標題列的數量）。</summary>
    public void Toggle() => IsOpen = !IsOpen;

    /// <summary>綁定「開啟需要處理中心」的命令（命令面板以它從鍵盤開啟中心）。</summary>
    public void BindCommand(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.AttentionOpen, _ => IsOpen = true);
    }

    /// <summary>關閉中心並執行一列的主要動作。</summary>
    public void Invoke(AttentionRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        IsOpen = false;
        _attention.Invoke(row.Item.PrimaryAction);
    }

    /// <summary>略過一列；不能略過的列不做任何事。中心保持開啟。</summary>
    public void Dismiss(AttentionRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        _attention.Dismiss(row.Key);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _attention.ItemsChanged -= OnItemsChanged;
    }

    private void ShowOldest()
    {
        IsOpen = false;
        _attention.ShowOldest();
    }

    private void OnItemsChanged(object? sender, EventArgs e) => Rebuild();

    /// <summary>同一個鍵的列沿用，清單重新排列時選取與鍵盤焦點才不會遺失。</summary>
    private void Rebuild()
    {
        IReadOnlyList<AttentionItem> items = _attention.Items;
        var desired = new List<AttentionRowViewModel>(items.Count);
        foreach (AttentionItem item in items)
        {
            if (!_rowsByKey.TryGetValue(item.Key, out AttentionRowViewModel? row))
            {
                row = new AttentionRowViewModel(this);
                _rowsByKey[item.Key] = row;
            }

            row.Update(item, DiagnosticsText.LocalTime(item.OccurredAt, _time));
            desired.Add(row);
        }

        HashSet<string> keys = new(items.Select(item => item.Key), StringComparer.Ordinal);
        foreach (string gone in _rowsByKey.Keys.Where(key => !keys.Contains(key)).ToList())
        {
            _rowsByKey.Remove(gone);
        }

        if (Rows.SequenceEqual(desired))
        {
            return;
        }

        bool wasEmpty = IsEmpty;
        for (int index = Rows.Count - 1; index >= 0; index--)
        {
            if (!keys.Contains(Rows[index].Key))
            {
                Rows.RemoveAt(index);
            }
        }

        for (int index = 0; index < desired.Count; index++)
        {
            int current = Rows.IndexOf(desired[index]);
            if (current < 0)
            {
                Rows.Insert(index, desired[index]);
            }
            else if (current != index)
            {
                Rows.Move(current, index);
            }
        }

        if (wasEmpty != IsEmpty)
        {
            OnPropertyChanged(nameof(IsEmpty));
        }
    }
}

/// <summary>需要處理中心的一列。內容隨項目更新，同一個鍵沿用同一個執行個體。</summary>
public sealed class AttentionRowViewModel : ObservableObject
{
    private AttentionItem _item = null!;
    private string _time = string.Empty;

    internal AttentionRowViewModel(AttentionCenterViewModel owner)
    {
        InvokeCommand = new RelayCommand(() => owner.Invoke(this));
        DismissCommand = new RelayCommand(() => owner.Dismiss(this));
    }

    /// <summary>最近一次的項目。</summary>
    public AttentionItem Item => _item;

    /// <summary>去重的鍵。</summary>
    public string Key => _item.Key;

    public string Title => _item.Title;

    public string Description => _item.Description;

    /// <summary>發生的時間（當地時間）。</summary>
    public string Time => _time;

    /// <summary>主要動作按鈕上的文字。</summary>
    public string ActionLabel => _item.PrimaryAction.Label;

    /// <summary>主要動作按鈕的輔助名稱：動作加上項目的標題，讀出時才知道是哪一列的動作。</summary>
    public string ActionName => AttentionStrings.Format("Row.ActionName", ActionLabel, Title);

    /// <summary>可以略過。</summary>
    public bool CanDismiss => _item.CanDismiss;

    /// <summary>「略過」。</summary>
    public string DismissLabel { get; } = AttentionStrings.Get("Row.Dismiss");

    /// <summary>「略過」按鈕的輔助名稱。</summary>
    public string DismissName => AttentionStrings.Format("Row.DismissName", Title);

    /// <summary>錯誤（否則是警告）：決定圖示與顏色。</summary>
    public bool IsError => _item.Severity == AttentionSeverity.Error;

    /// <summary>輔助技術讀出的名稱：標題、說明與時間。</summary>
    public string AutomationName => AttentionStrings.Format("Row.Name", Title, Description, Time);

    /// <summary>執行主要動作（先關閉中心）。</summary>
    public IRelayCommand InvokeCommand { get; }

    /// <summary>略過這一列。</summary>
    public IRelayCommand DismissCommand { get; }

    /// <summary>清單容器為每個資料項目建立的輔助節點以這個字串為名稱。</summary>
    public override string ToString() => AutomationName;

    internal void Update(AttentionItem item, string time)
    {
        bool changed = !Equals(_item, item) || _time != time;
        _item = item;
        _time = time;
        if (changed)
        {
            // 內容一次換掉：以空白的屬性名稱通知全部
            OnPropertyChanged(string.Empty);
        }
    }
}
