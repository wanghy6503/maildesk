using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Feedback;

/// <summary>
/// 內容區頂端的通知列。同一個識別碼只有一則；依嚴重程度、再依第一次發布的順序排列；
/// 收合時最多顯示 <see cref="VisibleLimit"/> 則，其餘計入「還有 N 則」。只能在介面執行緒上呼叫。
/// </summary>
public sealed class NotificationBarService : ObservableObject
{
    /// <summary>收合時最多同時顯示的則數。</summary>
    public const int VisibleLimit = 3;

    private readonly IAnnouncer _announcer;
    private readonly StringTable _text = StringTable.For<FeedbackStrings>();
    private readonly List<(Notification Notification, long Sequence)> _entries = [];
    private readonly HashSet<string> _dismissed = new(StringComparer.Ordinal);
    private long _sequence;
    private bool _isExpanded;

    public NotificationBarService(IAnnouncer announcer)
    {
        ArgumentNullException.ThrowIfNull(announcer);
        _announcer = announcer;
        CollapseText = _text["NotificationCollapse"];
    }

    /// <summary>所有通知，已排序。</summary>
    public IReadOnlyList<Notification> Items { get; private set; } = [];

    /// <summary>目前要顯示的通知：展開時是全部，收合時是前 <see cref="VisibleLimit"/> 則。</summary>
    public IReadOnlyList<Notification> VisibleItems => IsExpanded ? Items : [.. Items.Take(VisibleLimit)];

    /// <summary>收合時沒有顯示的則數；展開時為 0。</summary>
    public int HiddenCount => IsExpanded ? 0 : OverflowCount;

    /// <summary>通知超過上限，需要顯示展開或收合的按鈕。</summary>
    public bool HasOverflow => OverflowCount > 0;

    /// <summary>收合時展開按鈕的文字，例如「還有 2 則」。</summary>
    public string OverflowText => _text.Format("NotificationOverflow", OverflowCount);

    /// <summary>展開時收合按鈕的文字。</summary>
    public string CollapseText { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value && HasOverflow))
            {
                OnPropertyChanged(nameof(VisibleItems));
                OnPropertyChanged(nameof(HiddenCount));
            }
        }
    }

    private int OverflowCount => Math.Max(0, Items.Count - VisibleLimit);

    /// <summary>
    /// 發布或更新一則通知。同一個識別碼已經存在時更新內容、保留原本的位置，不再朗讀；
    /// 新的通知朗讀一次。使用者在這次執行中關閉過的識別碼，除非 <see cref="Notification.ShowAgainAfterDismissed"/>，否則忽略。
    /// </summary>
    public void Publish(Notification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentException.ThrowIfNullOrWhiteSpace(notification.Id);
        if (notification.Actions.Count > 2)
        {
            throw new ArgumentException("A notification can have at most two actions.", nameof(notification));
        }

        if (_dismissed.Contains(notification.Id))
        {
            if (!notification.ShowAgainAfterDismissed)
            {
                return;
            }

            _dismissed.Remove(notification.Id);
        }

        int index = _entries.FindIndex(entry => entry.Notification.Id == notification.Id);
        if (index >= 0)
        {
            _entries[index] = (notification, _entries[index].Sequence);
        }
        else
        {
            _entries.Add((notification, ++_sequence));
            _announcer.Announce(_text.Format("NotificationAnnouncement", notification.Title, notification.Message));
        }

        Refresh();
    }

    /// <summary>問題解決時由發布者移除。不影響使用者關閉的紀錄。</summary>
    /// <returns>有這則通知時為 <see langword="true"/>。</returns>
    public bool Remove(string id)
    {
        if (_entries.RemoveAll(entry => entry.Notification.Id == id) == 0)
        {
            return false;
        }

        Refresh();
        return true;
    }

    /// <summary>使用者關閉通知；同一個識別碼在這次執行中不再出現，除非發布者明確指定。</summary>
    /// <returns>通知存在而且可以關閉時為 <see langword="true"/>。</returns>
    public bool Dismiss(string id)
    {
        if (Find(id) is not { IsDismissible: true })
        {
            return false;
        }

        _dismissed.Add(id);
        return Remove(id);
    }

    /// <summary>執行通知的第 <paramref name="index"/> 個動作。通知不因此移除，問題解決時由發布者移除。</summary>
    public Task InvokeActionAsync(string id, int index)
    {
        Notification notification = Find(id) ?? throw new ArgumentException($"There is no notification with the id '{id}'.", nameof(id));
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, notification.Actions.Count);
        return notification.Actions[index].RunAsync(() => { });
    }

    public void ToggleExpanded() => IsExpanded = !IsExpanded;

    private Notification? Find(string id) => _entries.Find(entry => entry.Notification.Id == id).Notification;

    private void Refresh()
    {
        Items = [.. _entries.OrderByDescending(entry => entry.Notification.Severity).ThenBy(entry => entry.Sequence).Select(entry => entry.Notification)];
        if (!HasOverflow)
        {
            _isExpanded = false;
            OnPropertyChanged(nameof(IsExpanded));
        }

        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(VisibleItems));
        OnPropertyChanged(nameof(HiddenCount));
        OnPropertyChanged(nameof(HasOverflow));
        OnPropertyChanged(nameof(OverflowText));
    }
}
