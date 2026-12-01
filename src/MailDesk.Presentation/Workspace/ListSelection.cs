using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Workspace;

/// <summary>離開一個檢視時保存在記憶體中的狀態，回到該檢視時還原。</summary>
/// <param name="Selected">選取的討論串。</param>
/// <param name="Anchor">錨點。</param>
/// <param name="Lead">前導項目。</param>
/// <param name="ScrollAnchor">畫面上第一個可見的項目。</param>
/// <param name="IsSelectAll">選取是由全選產生的。</param>
/// <param name="LoadedCount">離開時已載入的項目數；還原時至少載入這麼多，選取的項目才不會因為尚未載入而被當成已不存在。</param>
internal sealed record SavedViewState(
    IReadOnlySet<ThreadId> Selected,
    ThreadId? Anchor,
    ThreadId? Lead,
    ThreadId? ScrollAnchor,
    bool IsSelectAll,
    int LoadedCount);

/// <summary>
/// 一個檢視的選取、錨點、前導項目與捲動錨點。全部以識別碼保存，「相鄰」、「範圍」、
/// 「第一個」與「最後一個」都以目前已載入的項目與順序為準。
/// </summary>
/// <remarks>
/// 不變條件：選取、錨點、前導項目與捲動錨點只會指向已載入的項目（或沒有）。
/// </remarks>
internal sealed class ListSelection
{
    private readonly List<ThreadId> _items = [];
    private readonly Dictionary<ThreadId, int> _positions = [];
    private readonly HashSet<ThreadId> _selected = [];

    public IReadOnlyList<ThreadId> Items => _items;

    public int Count => _selected.Count;

    public ThreadId? Anchor { get; private set; }

    public ThreadId? Lead { get; private set; }

    public ThreadId? ScrollAnchor { get; private set; }

    public bool IsSelectAll { get; private set; }

    /// <summary>選取的集合每改變一次就加一；用來判斷「選取是否再次改變」。</summary>
    public int Version { get; private set; }

    /// <summary>選取的項目，依清單順序排列。</summary>
    public IReadOnlyList<ThreadId> Selected => [.. _items.Where(_selected.Contains)];

    /// <summary>剛好選取一個項目時是該項目。</summary>
    public ThreadId? Single => _selected.Count == 1 ? _selected.First() : null;

    public bool Contains(ThreadId thread) => _selected.Contains(thread);

    public bool Has(ThreadId thread) => _positions.ContainsKey(thread);

    public void Click(ThreadId thread)
    {
        if (!Has(thread))
        {
            return;
        }

        Select([thread], isSelectAll: false);
        Anchor = thread;
        Lead = thread;
    }

    public void Toggle(ThreadId thread)
    {
        if (!Has(thread))
        {
            return;
        }

        HashSet<ThreadId> next = [.. _selected];
        if (!next.Remove(thread))
        {
            next.Add(thread);
        }

        Select(next, isSelectAll: false);
        Anchor = thread;
        Lead = thread;
    }

    public void SelectRange(ThreadId thread, bool addToSelection)
    {
        if (!Has(thread))
        {
            return;
        }

        // 沒有錨點時以第一個項目為錨點，之後的範圍選取都從同一個起點延伸
        Anchor ??= _items[0];
        List<ThreadId> range = Range(Anchor.Value, thread);
        Select(addToSelection ? _selected.Concat(range) : range, isSelectAll: false);
        Lead = thread;
    }

    public void Move(int direction)
    {
        if (Adjacent(direction) is { } target)
        {
            Click(target);
        }
    }

    public void Extend(int direction)
    {
        if (Adjacent(direction) is { } target)
        {
            SelectRange(target, addToSelection: false);
        }
    }

    public void MoveLead(int direction)
    {
        if (Adjacent(direction) is { } target)
        {
            Lead = target;
        }
    }

    public void ToggleLead()
    {
        if (Lead is not { } lead)
        {
            return;
        }

        HashSet<ThreadId> next = [.. _selected];
        if (!next.Remove(lead))
        {
            next.Add(lead);
        }

        Select(next, isSelectAll: false);
        Anchor = lead;
    }

    public void JumpToEdge(int direction, bool extend)
    {
        if (_items.Count > 0)
        {
            JumpTo(direction < 0 ? 0 : _items.Count - 1, extend);
        }
    }

    public void Page(int direction, int pageSize, bool extend)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        if (_items.Count == 0)
        {
            return;
        }

        // 沒有前導項目時與方向鍵相同：向下從第一個開始，向上從最後一個開始
        int target = Lead is { } lead
            ? Math.Clamp(_positions[lead] + (direction * pageSize), 0, _items.Count - 1)
            : direction > 0 ? 0 : _items.Count - 1;
        JumpTo(target, extend);
    }

    public void SelectAll()
    {
        if (_items.Count == 0)
        {
            return;
        }

        Select(_items, isSelectAll: true);
        Anchor = _items[0];
        Lead ??= _items[0];
    }

    public void Collapse()
    {
        Select(Lead is { } lead ? [lead] : [], isSelectAll: false);

        // 收合之後等同於只選取前導項目：之後的範圍選取由它開始
        if (Lead is not null)
        {
            Anchor = Lead;
        }
    }

    public IReadOnlyList<ThreadId> DragItems(ThreadId thread) => Contains(thread) ? Selected : [thread];

    public void SetScrollAnchor(ThreadId? thread)
    {
        if (thread is null || Has(thread.Value))
        {
            ScrollAnchor = thread;
        }
    }

    /// <summary>清空所有狀態與已載入的項目；切換到另一個檢視時使用。</summary>
    public void Clear()
    {
        ReplaceItems([]);
        _selected.Clear();
        Anchor = null;
        Lead = null;
        ScrollAnchor = null;
        IsSelectAll = false;
        Version++;
    }

    /// <summary>載入新檢視的第一批項目，並還原保存的狀態，去掉已不存在的項目。</summary>
    public void Reset(IReadOnlyList<ThreadId> items, SavedViewState? saved)
    {
        ReplaceItems(items);
        _selected.Clear();
        if (saved is not null)
        {
            _selected.UnionWith(saved.Selected.Where(Has));
            Anchor = Existing(saved.Anchor);
            Lead = Existing(saved.Lead);
            ScrollAnchor = Existing(saved.ScrollAnchor);
            IsSelectAll = saved.IsSelectAll && _selected.Count > 0;
        }

        Version++;
    }

    public SavedViewState Capture() => new(_selected.ToHashSet(), Anchor, Lead, ScrollAnchor, IsSelectAll, _items.Count);

    /// <summary>
    /// 套用清單內容的變動。新增、更新與順序改變不影響選取、錨點與前導項目；
    /// 移除依原因處理：本機操作讓選取變空時前進到相鄰的項目，其他來源的移除不自動選取。
    /// </summary>
    public void Update(IReadOnlyList<ThreadId> items, IReadOnlyList<ThreadRemoval> removals)
    {
        List<ThreadId> old = [.. _items];
        Dictionary<ThreadId, int> oldPositions = new(_positions);
        ReplaceItems(items);
        List<ThreadId> gone = [.. old.Where(thread => !Has(thread))];
        if (gone.Count == 0)
        {
            return;
        }

        var reasons = new Dictionary<ThreadId, RemovalReason>();
        foreach (ThreadRemoval removal in removals)
        {
            reasons[removal.Thread] = removal.Reason;
        }

        bool hadSelection = _selected.Count > 0;
        List<ThreadId> goneSelected = [.. gone.Where(_selected.Contains)];
        if (goneSelected.Count > 0)
        {
            _selected.ExceptWith(goneSelected);
            Version++;
        }

        // 原位置之後第一個仍存在的項目；沒有時是原位置之前最近的一個
        ThreadId? Survivor(ThreadId removed)
        {
            int at = oldPositions[removed];
            for (int i = at + 1; i < old.Count; i++)
            {
                if (Has(old[i]))
                {
                    return old[i];
                }
            }

            for (int i = at - 1; i >= 0; i--)
            {
                if (Has(old[i]))
                {
                    return old[i];
                }
            }

            return _items.Count > 0 ? _items[0] : null;
        }

        bool removedByUser = goneSelected.Any(thread =>
            reasons.GetValueOrDefault(thread, RemovalReason.OtherSource) == RemovalReason.LocalAction);
        if (hadSelection && _selected.Count == 0 && removedByUser)
        {
            ThreadId? next = Survivor(goneSelected[0]);
            if (next is { } advanced)
            {
                _selected.Add(advanced);
                Version++;
            }

            Anchor = next;
            Lead = next;
            IsSelectAll = false;
        }
        else
        {
            if (Lead is { } lead && !Has(lead))
            {
                Lead = Survivor(lead);
            }

            if (Anchor is { } anchor && !Has(anchor))
            {
                Anchor = Lead;
            }
        }

        if (ScrollAnchor is { } scroll && !Has(scroll))
        {
            ScrollAnchor = Survivor(scroll);
        }

        if (_selected.Count == 0)
        {
            IsSelectAll = false;
        }
    }

    private void JumpTo(int index, bool extend)
    {
        ThreadId target = _items[index];
        if (target == Lead)
        {
            return;
        }

        if (extend)
        {
            SelectRange(target, addToSelection: false);
        }
        else
        {
            Click(target);
        }
    }

    private ThreadId? Adjacent(int direction)
    {
        if (_items.Count == 0)
        {
            return null;
        }

        if (Lead is not { } lead)
        {
            return direction > 0 ? _items[0] : _items[^1];
        }

        int index = _positions[lead] + direction;
        return index >= 0 && index < _items.Count ? _items[index] : null;
    }

    private List<ThreadId> Range(ThreadId from, ThreadId to)
    {
        int start = _positions[from];
        int end = _positions[to];
        return _items.GetRange(Math.Min(start, end), Math.Abs(end - start) + 1);
    }

    private void Select(IEnumerable<ThreadId> threads, bool isSelectAll)
    {
        HashSet<ThreadId> next = [.. threads];
        if (!next.SetEquals(_selected))
        {
            _selected.Clear();
            _selected.UnionWith(next);
            Version++;
        }

        IsSelectAll = isSelectAll;
    }

    private void ReplaceItems(IReadOnlyList<ThreadId> items)
    {
        _items.Clear();
        _items.AddRange(items);
        _positions.Clear();
        for (int i = 0; i < _items.Count; i++)
        {
            _positions[_items[i]] = i;
        }
    }

    private ThreadId? Existing(ThreadId? thread) => thread is { } value && Has(value) ? value : null;
}
