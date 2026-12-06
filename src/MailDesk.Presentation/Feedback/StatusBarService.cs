using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Feedback;

/// <summary>進行中的背景工作，例如同步一個帳號。</summary>
/// <param name="Id">穩定的識別碼，用來更新與結束。</param>
/// <param name="Description">說明，例如「正在同步收件匣」。</param>
public sealed record Activity(string Id, string Description)
{
    /// <summary>進度，0 到 1；不確定時為 <see langword="null"/>。</summary>
    public double? Progress { get; init; }

    /// <summary>所屬帳號的名稱；不屬於特定帳號時為 <see langword="null"/>。</summary>
    public string? AccountName { get; init; }
}

/// <summary>狀態列目前顯示的是哪一種狀態。</summary>
public enum StatusKind
{
    /// <summary>沒有進行中的工作，顯示閒置的文字。</summary>
    Idle,

    /// <summary>有進行中的工作。</summary>
    Busy,

    /// <summary>有需要注意的連線狀態。</summary>
    Attention,
}

/// <summary>
/// 狀態列與活動面板。狀態列只顯示最重要的一項：需要注意的連線狀態優先，其次是進行中的工作
/// （一項時顯示說明、多項時顯示數量），都沒有時顯示發布者提供的閒置文字。只能在介面執行緒上呼叫。
/// </summary>
public sealed class StatusBarService : ObservableObject
{
    private readonly StringTable _text = StringTable.For<FeedbackStrings>();
    private readonly List<Activity> _activities = [];
    private string? _connectionAlert;
    private string? _pendingChanges;
    private string? _notice;
    private string _idleText = string.Empty;

    public StatusBarService()
    {
        ActivityPanelTitle = _text["ActivityPanelTitle"];
        ActivityPanelEmptyText = _text["ActivityPanelEmpty"];
    }

    /// <summary>所有進行中的工作，依開始的順序；活動面板列出這些。</summary>
    public IReadOnlyList<Activity> Activities { get; private set; } = [];

    public StatusKind Kind => _pendingChanges is not null || _connectionAlert is not null
        ? StatusKind.Attention
        : _activities.Count > 0 ? StatusKind.Busy : StatusKind.Idle;

    /// <summary>狀態列左側的文字。</summary>
    public string StatusText => Kind switch
    {
        StatusKind.Attention => _pendingChanges ?? _connectionAlert!,
        StatusKind.Busy when _activities.Count == 1 => _activities[0].Description,
        StatusKind.Busy => _text.Format("ActivitiesInProgress", _activities.Count),
        _ => _notice ?? _idleText,
    };

    /// <summary>沒有任何工作與警示時顯示的文字，例如上次同步的時間；由發布者提供。</summary>
    public string IdleText
    {
        get => _idleText;
        set
        {
            if (SetProperty(ref _idleText, value ?? string.Empty))
            {
                OnStatusChanged();
            }
        }
    }

    /// <summary>需要注意的連線狀態，例如「離線」；沒有時為 <see langword="null"/>。</summary>
    public string? ConnectionAlert
    {
        get => _connectionAlert;
        set
        {
            if (SetProperty(ref _connectionAlert, string.IsNullOrWhiteSpace(value) ? null : value))
            {
                OnStatusChanged();
            }
        }
    }

    /// <summary>
    /// 還沒送到伺服器的本機變更，例如「3 個變更等待送出」；沒有時為 <see langword="null"/>。
    /// 它說明的是使用者自己做的變更去了哪裡，比一般的連線警示具體，所以在狀態列上優先顯示。
    /// </summary>
    public string? PendingChanges
    {
        get => _pendingChanges;
        set
        {
            if (SetProperty(ref _pendingChanges, string.IsNullOrWhiteSpace(value) ? null : value))
            {
                OnStatusChanged();
            }
        }
    }

    /// <summary>
    /// 一項功能暫時無法使用之類的說明，例如「台灣繁體顯示暫時無法使用」；沒有時為 <see langword="null"/>。
    /// 它不是連線狀態也不是工作，所以不改變 <see cref="Kind"/>，只在沒有警示與工作時取代閒置的文字。
    /// </summary>
    public string? Notice
    {
        get => _notice;
        set
        {
            if (SetProperty(ref _notice, string.IsNullOrWhiteSpace(value) ? null : value))
            {
                OnStatusChanged();
            }
        }
    }

    public string ActivityPanelTitle { get; }

    public string ActivityPanelEmptyText { get; }

    /// <summary>開始一項工作；同一個識別碼已經在進行時視為更新。</summary>
    public void Start(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentException.ThrowIfNullOrWhiteSpace(activity.Id);
        int index = IndexOf(activity.Id);
        if (index >= 0)
        {
            _activities[index] = activity;
        }
        else
        {
            _activities.Add(activity);
        }

        OnActivitiesChanged();
    }

    /// <summary>更新進行中的工作；工作已經結束時忽略，背景工作的最後一次回報可能晚於結束。</summary>
    public void Update(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        int index = IndexOf(activity.Id);
        if (index < 0)
        {
            return;
        }

        _activities[index] = activity;
        OnActivitiesChanged();
    }

    public void Finish(string id)
    {
        int index = IndexOf(id);
        if (index < 0)
        {
            return;
        }

        _activities.RemoveAt(index);
        OnActivitiesChanged();
    }

    private int IndexOf(string id) => _activities.FindIndex(activity => activity.Id == id);

    private void OnActivitiesChanged()
    {
        Activities = [.. _activities];
        OnPropertyChanged(nameof(Activities));
        OnStatusChanged();
    }

    private void OnStatusChanged()
    {
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(StatusText));
    }
}
