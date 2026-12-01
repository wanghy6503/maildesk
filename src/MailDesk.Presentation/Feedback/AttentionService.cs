using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Feedback;

/// <summary>
/// 需要使用者處理的項目數量，顯示在標題列。各來源（例如寄送佇列、同步）以項目的識別碼登記與移除；
/// 同一個項目被多個來源登記只算一次，所有登記它的來源都移除後才不再計算。只能在介面執行緒上呼叫。
/// </summary>
public sealed class AttentionService : ObservableObject
{
    private readonly StringTable _text = StringTable.For<FeedbackStrings>();
    private readonly Dictionary<string, HashSet<string>> _sourcesByItem = new(StringComparer.Ordinal);

    /// <summary>不重複的項目數。</summary>
    public int Count => _sourcesByItem.Count;

    /// <summary>數量為零時介面不顯示。</summary>
    public bool IsVisible => Count > 0;

    /// <summary>輔助名稱與工具提示的文字。</summary>
    public string Text => _text.Format("AttentionCount", Count);

    public void Add(string source, string itemId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        if (!_sourcesByItem.TryGetValue(itemId, out HashSet<string>? sources))
        {
            sources = new HashSet<string>(StringComparer.Ordinal);
            _sourcesByItem.Add(itemId, sources);
        }

        if (sources.Add(source) && sources.Count == 1)
        {
            OnCountChanged();
        }
    }

    public void Remove(string source, string itemId)
    {
        if (!_sourcesByItem.TryGetValue(itemId, out HashSet<string>? sources) || !sources.Remove(source) || sources.Count > 0)
        {
            return;
        }

        _sourcesByItem.Remove(itemId);
        OnCountChanged();
    }

    private void OnCountChanged()
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(Text));
    }
}
