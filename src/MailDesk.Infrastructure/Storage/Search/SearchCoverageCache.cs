using MailDesk.Core.Search;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>
/// 涵蓋範圍中兩個計數（參與的郵件數、內文已索引的郵件數）的快取。計數只由範圍與結構化條件決定，與文字無關，
/// 所以同一個範圍中換一個詞搜尋可以直接沿用；計數要讀範圍內所有的郵件，郵件很多時是搜尋中最貴的一步。
/// </summary>
/// <remarks>
/// <para>
/// 任何變更集與全文索引補上的進度都可能改變計數，它們發生時版本加一並清空快取。讀取之前先取得 <see cref="Version"/>，
/// 讀取交易的快照因此至少包含那個版本之前的所有提交；只有版本相同時才使用或存入快取，所以不會用到比快照舊的計數。
/// 回補未完成的帳號與補上的進度不在快取中，每次讀取時另外取得（它們不一定伴隨變更集）。
/// </para>
/// <para>可以在任何執行緒上使用。</para>
/// </remarks>
internal sealed class SearchCoverageCache
{
    // 範圍與條件的組合不多；超過時整個清空，不需要逐項淘汰
    private const int Capacity = 32;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, SearchCoverageCounts> _entries = new(StringComparer.Ordinal);
    private long _version;

    /// <summary>以變更集與索引進度的通知讓快取失效；訂閱與這個快取同壽命（清單來源是應用程式層級的單一實例）。</summary>
    public SearchCoverageCache(IChangeSetFeed changes, ISearchIndexStatus? indexStatus)
    {
        ArgumentNullException.ThrowIfNull(changes);
        _ = changes.Subscribe(_ => Invalidate());
        if (indexStatus is not null)
        {
            indexStatus.Changed += (_, _) => Invalidate();
        }
    }

    /// <summary>目前的版本；在開始讀取之前取得。</summary>
    public long Version => Interlocked.Read(ref _version);

    /// <summary>版本仍是 <paramref name="version"/> 時，傳回 <paramref name="key"/> 的計數。</summary>
    public bool TryGet(string key, long version, out SearchCoverageCounts counts)
    {
        lock (_gate)
        {
            if (version == _version && _entries.TryGetValue(key, out counts))
            {
                return true;
            }
        }

        counts = default;
        return false;
    }

    /// <summary>版本仍是 <paramref name="version"/> 時存入計數；之後有變更的話這份計數可能已經過時，所以丟棄。</summary>
    public void Store(string key, long version, SearchCoverageCounts counts)
    {
        lock (_gate)
        {
            if (version != _version)
            {
                return;
            }

            if (_entries.Count >= Capacity)
            {
                _entries.Clear();
            }

            _entries[key] = counts;
        }
    }

    private void Invalidate()
    {
        lock (_gate)
        {
            Interlocked.Increment(ref _version);
            _entries.Clear();
        }
    }
}

/// <summary>涵蓋範圍的兩個計數。</summary>
/// <param name="Messages">範圍內參與搜尋的郵件數。</param>
/// <param name="IndexedBodies">其中內文已經索引的郵件數。</param>
internal readonly record struct SearchCoverageCounts(int Messages, int IndexedBodies);
