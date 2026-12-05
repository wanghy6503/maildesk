using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Feedback;

/// <summary>
/// 需要使用者處理的項目數量，顯示在標題列。各來源（例如寄送佇列、同步）以項目的識別碼登記與移除；
/// 同一個項目被多個來源登記只算一次，所有登記它的來源都移除後才不再計算。只能在介面執行緒上呼叫。
/// </summary>
/// <remarks>
/// 來源登記項目時可以附上「前往」的動作（例如開啟待寄匣並選取那一列）；標題列的需要處理以 <see cref="ShowOldest"/>
/// 前往最早登記、仍需要處理的項目。
/// </remarks>
public sealed class AttentionService : ObservableObject
{
    private readonly StringTable _text = StringTable.For<FeedbackStrings>();

    // 項目 → 登記它的來源與該來源提供的前往動作；另記項目登記的先後
    private readonly Dictionary<string, Dictionary<string, Action?>> _sourcesByItem = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];

    /// <summary>不重複的項目數。</summary>
    public int Count => _sourcesByItem.Count;

    /// <summary>數量為零時介面不顯示。</summary>
    public bool IsVisible => Count > 0;

    /// <summary>輔助名稱與工具提示的文字。</summary>
    public string Text => _text.Format("AttentionCount", Count);

    public void Add(string source, string itemId) => Add(source, itemId, show: null);

    /// <summary>登記一個項目。</summary>
    /// <param name="source">來源名稱。</param>
    /// <param name="itemId">項目的識別碼；不同來源以相同的識別碼登記同一個項目。</param>
    /// <param name="show">前往這個項目的動作；沒有時為 <see langword="null"/>。同一個來源再次登記時以新的取代。</param>
    public void Add(string source, string itemId, Action? show)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        if (!_sourcesByItem.TryGetValue(itemId, out Dictionary<string, Action?>? sources))
        {
            sources = new Dictionary<string, Action?>(StringComparer.Ordinal);
            _sourcesByItem.Add(itemId, sources);
            _order.Add(itemId);
        }

        bool added = sources.TryAdd(source, show);
        if (!added)
        {
            sources[source] = show;
        }

        if (added && sources.Count == 1)
        {
            OnCountChanged();
        }
    }

    public void Remove(string source, string itemId)
    {
        if (!_sourcesByItem.TryGetValue(itemId, out Dictionary<string, Action?>? sources) || !sources.Remove(source) || sources.Count > 0)
        {
            return;
        }

        _sourcesByItem.Remove(itemId);
        _order.Remove(itemId);
        OnCountChanged();
    }

    /// <summary>
    /// 前往最早登記、仍需要處理的項目：執行登記它的來源所提供的前往動作。
    /// </summary>
    /// <returns>
    /// 已前往時為真；沒有任何項目，或最早的項目沒有前往的動作時為假，由呼叫端決定要顯示什麼（例如打開活動明細）。
    /// </returns>
    public bool ShowOldest()
    {
        if (_order.Count == 0 || _sourcesByItem[_order[0]].Values.FirstOrDefault(show => show is not null) is not { } show)
        {
            return false;
        }

        show();
        return true;
    }

    private void OnCountChanged()
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(Text));
    }
}
