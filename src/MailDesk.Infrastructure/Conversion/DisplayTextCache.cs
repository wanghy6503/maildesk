using MailDesk.Core.Conversion;

namespace MailDesk.Infrastructure.Conversion;

/// <summary>短文字轉換結果的鍵：原文、模式，以及影響結果的引擎、字典與保護詞的版本。</summary>
internal readonly record struct DisplayTextKey(string Text, ChineseConversionMode Mode, string EngineVersion, string DictionaryVersion, int TermsVersion);

/// <summary>
/// 清單的主旨與摘要等短文字的轉換結果，保存在記憶體中最近使用的 <see cref="Capacity"/> 筆；不寫入磁碟。
/// 可以由多個執行緒同時使用。
/// </summary>
internal sealed class DisplayTextCache
{
    public const int Capacity = 4096;

    private readonly Lock _lock = new();
    private readonly Dictionary<DisplayTextKey, LinkedListNode<(DisplayTextKey Key, string Value)>> _entries = [];
    private readonly LinkedList<(DisplayTextKey Key, string Value)> _recent = new();

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    public bool TryGet(DisplayTextKey key, out string? value)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out LinkedListNode<(DisplayTextKey, string)>? node))
            {
                _recent.Remove(node);
                _recent.AddFirst(node);
                value = node.Value.Item2;
                return true;
            }
        }

        value = null;
        return false;
    }

    public void Add(DisplayTextKey key, string value)
    {
        lock (_lock)
        {
            if (_entries.Remove(key, out LinkedListNode<(DisplayTextKey, string)>? existing))
            {
                _recent.Remove(existing);
            }

            _entries[key] = _recent.AddFirst((key, value));
            while (_entries.Count > Capacity)
            {
                LinkedListNode<(DisplayTextKey Key, string Value)> oldest = _recent.Last!;
                _recent.RemoveLast();
                _entries.Remove(oldest.Value.Key);
            }
        }
    }
}
