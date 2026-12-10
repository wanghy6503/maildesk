using MailDesk.Core.Calendar;

namespace MailDesk.Infrastructure.Calendar.Writes;

/// <summary>復原堆疊的項目中，最近一筆意圖確認之後要更新的快照。</summary>
internal enum CalendarUndoSide
{
    /// <summary>動作之前的快照（復原的意圖確認之後）。</summary>
    Before,

    /// <summary>動作之後的快照（動作或重做的意圖確認之後）。</summary>
    After,
}

/// <summary>
/// 一個項目中受影響的一個資源：所在的行事曆、資源與網址（重新建立或改名之後會改變），以及動作之前與之後本機顯示的內容
/// （不存在時為 <see langword="null"/>）。最近排入的意圖在伺服器上確認時，對應的快照改為伺服器確認的內容。
/// </summary>
internal sealed class CalendarUndoPart
{
    public CalendarUndoPart(CalendarId calendar, CalendarResourceId resource, Uri href, string? before, string? after, CalendarChangeId change)
    {
        Calendar = calendar;
        Resource = resource;
        Href = href;
        Before = before;
        After = after;
        PendingChange = change;
        PendingSide = CalendarUndoSide.After;
    }

    public CalendarId Calendar { get; }

    public CalendarResourceId Resource { get; private set; }

    public Uri Href { get; private set; }

    public string? Before { get; private set; }

    public string? After { get; private set; }

    public CalendarChangeId? PendingChange { get; private set; }

    public CalendarUndoSide PendingSide { get; private set; }

    /// <summary>新排入的意圖（復原或重做）：確認時更新 <paramref name="side"/> 的快照。</summary>
    public void Pending(CalendarChangeId change, CalendarResourceId? resource, CalendarUndoSide side)
    {
        PendingChange = change;
        PendingSide = side;
        if (resource is { } id)
        {
            Resource = id;
        }
    }

    /// <summary>意圖在伺服器上確認：快照改為伺服器的內容，網址改為確認的網址。</summary>
    public void Confirm(Uri href, string? content)
    {
        Href = href;
        if (PendingSide == CalendarUndoSide.After)
        {
            After = content;
        }
        else
        {
            Before = content;
        }

        PendingChange = null;
    }
}

/// <summary>復原堆疊的一個項目：一次使用者的動作影響的資源（分割有兩個）。</summary>
internal sealed record CalendarUndoEntry(long Id, IReadOnlyList<CalendarUndoPart> Parts);

/// <summary>
/// 行事曆的復原與重做堆疊：在記憶體中，最多 <c>limit</c> 個項目（超過時捨棄最舊的），新的動作清空重做。可以從任何執行緒使用。
/// </summary>
internal sealed class CalendarUndoHistory(int limit)
{
    private readonly Lock _gate = new();
    private readonly List<CalendarUndoEntry> _undo = [];
    private readonly List<CalendarUndoEntry> _redo = [];
    private long _next;

    public bool CanUndo
    {
        get
        {
            lock (_gate)
            {
                return _undo.Count > 0;
            }
        }
    }

    public bool CanRedo
    {
        get
        {
            lock (_gate)
            {
                return _redo.Count > 0;
            }
        }
    }

    /// <summary>新的動作：加在最上面，清空重做；傳回項目的識別碼。</summary>
    public long Push(IReadOnlyList<CalendarUndoPart> parts)
    {
        lock (_gate)
        {
            var entry = new CalendarUndoEntry(++_next, parts);
            _redo.Clear();
            _undo.Add(entry);
            if (_undo.Count > limit)
            {
                _undo.RemoveAt(0);
            }

            return entry.Id;
        }
    }

    /// <summary>取出要復原的項目：<paramref name="entry"/> 是指定的項目（不在堆疊中時為 <see langword="null"/>），沒有指定時是最上面的。</summary>
    public CalendarUndoEntry? TakeUndo(long? entry)
    {
        lock (_gate)
        {
            int index = entry is { } id ? _undo.FindIndex(item => item.Id == id) : _undo.Count - 1;
            if (index < 0)
            {
                return null;
            }

            CalendarUndoEntry found = _undo[index];
            _undo.RemoveAt(index);
            return found;
        }
    }

    /// <summary>取出最上面的重做項目；沒有時為 <see langword="null"/>。</summary>
    public CalendarUndoEntry? TakeRedo()
    {
        lock (_gate)
        {
            if (_redo.Count == 0)
            {
                return null;
            }

            CalendarUndoEntry found = _redo[^1];
            _redo.RemoveAt(_redo.Count - 1);
            return found;
        }
    }

    /// <summary>復原之後放到重做的最上面。</summary>
    public void PushRedo(CalendarUndoEntry entry)
    {
        lock (_gate)
        {
            _redo.Add(entry);
            if (_redo.Count > limit)
            {
                _redo.RemoveAt(0);
            }
        }
    }

    /// <summary>重做之後放回復原的最上面（不清空其餘的重做）。</summary>
    public void PushUndo(CalendarUndoEntry entry)
    {
        lock (_gate)
        {
            _undo.Add(entry);
            if (_undo.Count > limit)
            {
                _undo.RemoveAt(0);
            }
        }
    }

    /// <summary>一筆意圖在伺服器上確認：最近排入它的資源的快照改為伺服器確認的內容。</summary>
    public void Confirmed(CalendarChangeId change, CalendarResourceId resource, Uri href, string? content)
    {
        lock (_gate)
        {
            foreach (CalendarUndoPart part in _undo.Concat(_redo).SelectMany(entry => entry.Parts))
            {
                if (part.PendingChange == change && part.Resource == resource)
                {
                    part.Confirm(href, content);
                }
            }
        }
    }
}
