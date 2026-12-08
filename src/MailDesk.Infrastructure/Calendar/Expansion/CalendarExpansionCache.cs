using System.Runtime.InteropServices;
using System.Security.Cryptography;
using MailDesk.Core.Calendar;
using NodaTime;

namespace MailDesk.Infrastructure.Calendar.Expansion;

/// <summary>
/// 展開的快取：在記憶體中以資源為鍵，記錄它已展開的時間範圍與其中的發生。
/// </summary>
/// <remarks>
/// <para>
/// 要求的視窗在已展開的範圍內時直接取用；不在時把視窗前後各加 7 天補齊：與已展開的範圍重疊或相連時只展開缺少的部分並合併，
/// 否則重新展開並取代。一次發生跨過兩段時兩段都會產生它，合併時以 <c>UID</c> 與它的識別去掉重複的。
/// 一段的展開有系列只得到一部分（例如一個視窗中的次數超過上限）而這一段不只是要求的視窗時，以要求的視窗的邊界分段重新展開，
/// 讓要求的視窗得到它自己的上限，不被前後補齊的部分用掉。
/// </para>
/// <para>
/// 記錄的結果只在這些都相同時採用：ETag、原文（以雜湊比較：本機尚未同步的變更改變原文而 ETag 不變）、我的位址、所在的行事曆、
/// 是否有尚未同步的變更，以及本機時區；任何一項不同就重新展開。資源改變或被刪除時以 <see cref="Invalidate"/> 移除。
/// 以資源數限制大小，超過時移除最久沒有使用的。
/// </para>
/// <para>
/// 執行緒安全：展開在鎖之外進行，同一個資源同時被要求時可能各自展開一次，以較晚完成的為準（兩者都對應當時的原文）。
/// </para>
/// </remarks>
public sealed class CalendarExpansionCache
{
    /// <summary>預設保留的資源數。</summary>
    public const int DefaultCapacity = 2_000;

    /// <summary>補齊時視窗前後各加的範圍。</summary>
    public static readonly TimeSpan Padding = TimeSpan.FromDays(7);

    private readonly Func<CalendarResourceSnapshot, CalendarWindow, DateTimeZone, CancellationToken, CalendarResourceExpansion> _expand;
    private readonly int _capacity;
    private readonly Lock _gate = new();
    private readonly Dictionary<CalendarResourceId, LinkedListNode<Entry>> _entries = [];

    /// <summary>最近使用的在最前面。</summary>
    private readonly LinkedList<Entry> _recent = [];

    /// <summary>以 <see cref="CalendarResourceExpander.Expand"/> 展開，保留最近使用的 2,000 個資源。</summary>
    public CalendarExpansionCache()
        : this(CalendarResourceExpander.Expand, DefaultCapacity)
    {
    }

    /// <summary>以指定的展開方式與容量建立。</summary>
    /// <param name="expand">展開一個資源的一段時間（測試以它觀察展開的次數與範圍）。</param>
    /// <param name="capacity">保留的資源數。</param>
    public CalendarExpansionCache(Func<CalendarResourceSnapshot, CalendarWindow, DateTimeZone, CancellationToken, CalendarResourceExpansion> expand, int capacity)
    {
        ArgumentNullException.ThrowIfNull(expand);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _expand = expand;
        _capacity = capacity;
    }

    /// <summary>目前保留的資源數。</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>資源在視窗中的發生（與視窗重疊的，依開始時刻排序）；需要時展開並記錄。</summary>
    public IReadOnlyList<CalendarOccurrence> GetOccurrences(CalendarResourceSnapshot resource, CalendarWindow window, DateTimeZone localZone, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(localZone);
        if (window.End <= window.Start)
        {
            return [];
        }

        var key = Key.Of(resource, localZone);
        Entry? current;
        lock (_gate)
        {
            current = _entries.TryGetValue(resource.Id, out LinkedListNode<Entry>? node) && node.Value.Key == key ? Touch(node).Value : null;
        }

        if (current is not null && current.Covers(window))
        {
            return current.Within(window);
        }

        var padded = new CalendarWindow(Shift(window.Start, -Padding), Shift(window.End, Padding));
        Entry merged = current is not null && current.Touches(padded)
            ? current.Extend(padded, part => Expand(resource, part, window, localZone, cancellationToken))
            : Entry.Create(key, padded, Expand(resource, padded, window, localZone, cancellationToken));
        lock (_gate)
        {
            Store(resource.Id, merged);
        }

        return merged.Within(window);
    }

    /// <summary>移除這些資源的記錄（資源改變或被刪除）。</summary>
    public void Invalidate(IEnumerable<CalendarResourceId> resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        lock (_gate)
        {
            foreach (CalendarResourceId resource in resources)
            {
                if (_entries.Remove(resource, out LinkedListNode<Entry>? node))
                {
                    _recent.Remove(node);
                }
            }
        }
    }

    /// <summary>展開一段時間；有系列只得到一部分而這一段跨過要求的視窗的邊界時，在邊界分段各自展開。</summary>
    private List<CalendarResourceExpansion> Expand(CalendarResourceSnapshot resource, CalendarWindow part, CalendarWindow window, DateTimeZone zone, CancellationToken cancellationToken)
    {
        CalendarResourceExpansion whole = _expand(resource, part, zone, cancellationToken);
        DateTimeOffset[] cuts = [.. new[] { window.Start, window.End }.Where(cut => cut > part.Start && cut < part.End)];
        if (cuts.Length == 0 || !whole.Series.Values.Contains(CalendarExpansion.Partial))
        {
            return [whole];
        }

        List<CalendarResourceExpansion> pieces = [];
        DateTimeOffset from = part.Start;
        foreach (DateTimeOffset cut in cuts.Append(part.End))
        {
            pieces.Add(_expand(resource, new CalendarWindow(from, cut), zone, cancellationToken));
            from = cut;
        }

        return pieces;
    }

    private static DateTimeOffset Shift(DateTimeOffset value, TimeSpan span)
    {
        long ticks = value.UtcTicks + span.Ticks;
        return ticks <= DateTimeOffset.MinValue.UtcTicks ? DateTimeOffset.MinValue
            : ticks >= DateTimeOffset.MaxValue.UtcTicks ? DateTimeOffset.MaxValue
            : new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    private LinkedListNode<Entry> Touch(LinkedListNode<Entry> node)
    {
        _recent.Remove(node);
        _recent.AddFirst(node);
        return node;
    }

    private void Store(CalendarResourceId resource, Entry entry)
    {
        if (_entries.TryGetValue(resource, out LinkedListNode<Entry>? node))
        {
            node.Value = entry;
            Touch(node);
            return;
        }

        _entries[resource] = _recent.AddFirst(entry);
        while (_entries.Count > _capacity && _recent.Last is { } oldest)
        {
            _recent.RemoveLast();
            _entries.Remove(oldest.Value.Resource);
        }
    }

    /// <summary>決定記錄是否仍然適用的值。</summary>
    private sealed record Key(CalendarResourceId Resource, string ETag, string TextHash, string Addresses, CalendarId Calendar, bool HasUnsyncedChange, string Zone)
    {
        public static Key Of(CalendarResourceSnapshot resource, DateTimeZone zone) => new(
            resource.Id,
            resource.ETag,
            Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(resource.Text.AsSpan()))),
            string.Join('\n', resource.MyAddresses),
            resource.Calendar,
            resource.HasUnsyncedChange,
            zone.Id);
    }

    /// <summary>一個資源已展開的範圍與其中的發生（依開始時刻排序）。</summary>
    private sealed class Entry(Key key, CalendarWindow range, List<CalendarOccurrence> occurrences)
    {
        public Key Key { get; } = key;

        public CalendarResourceId Resource => Key.Resource;

        public static Entry Create(Key key, CalendarWindow range, List<CalendarResourceExpansion> parts) =>
            new Entry(key, new CalendarWindow(range.Start, range.Start), []).Merge(range, parts);

        public bool Covers(CalendarWindow window) => window.Start >= range.Start && window.End <= range.End;

        /// <summary>與範圍重疊或相連。</summary>
        public bool Touches(CalendarWindow window) => window.Start <= range.End && window.End >= range.Start;

        /// <summary>展開範圍兩端缺少的部分，與已有的合併。</summary>
        public Entry Extend(CalendarWindow window, Func<CalendarWindow, List<CalendarResourceExpansion>> expand)
        {
            List<CalendarResourceExpansion> parts = [];
            if (window.Start < range.Start)
            {
                parts.AddRange(expand(new CalendarWindow(window.Start, range.Start)));
            }

            if (window.End > range.End)
            {
                parts.AddRange(expand(new CalendarWindow(range.End, window.End)));
            }

            return Merge(window, parts);
        }

        /// <summary>加入展開的各段（去掉重複的發生），範圍擴大到也包含 <paramref name="window"/>。</summary>
        private Entry Merge(CalendarWindow window, List<CalendarResourceExpansion> parts)
        {
            List<CalendarOccurrence> merged = [.. occurrences];
            HashSet<(string Uid, CalendarTime? RecurrenceId)> known = [.. occurrences.Select(Identity)];
            foreach (CalendarOccurrence occurrence in parts.SelectMany(part => part.Occurrences))
            {
                if (known.Add(Identity(occurrence)))
                {
                    merged.Add(occurrence);
                }
            }

            merged.Sort(CalendarResourceExpander.Compare);
            var widened = new CalendarWindow(window.Start < range.Start ? window.Start : range.Start, window.End > range.End ? window.End : range.End);
            return new Entry(Key, widened, merged);
        }

        /// <summary>與視窗重疊的發生；長度為零的在視窗中時也算。</summary>
        public List<CalendarOccurrence> Within(CalendarWindow window) =>
        [
            .. occurrences.Where(occurrence => occurrence.StartsAt < window.End
                && (occurrence.EndsAt > window.Start || (occurrence.EndsAt == occurrence.StartsAt && occurrence.StartsAt >= window.Start))),
        ];

        private static (string Uid, CalendarTime? RecurrenceId) Identity(CalendarOccurrence occurrence) => (occurrence.Uid, occurrence.RecurrenceId);
    }
}
