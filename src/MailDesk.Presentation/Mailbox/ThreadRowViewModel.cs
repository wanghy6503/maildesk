using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Snooze;

namespace MailDesk.Presentation.Mailbox;

/// <summary>
/// 產生郵件列文字時需要的環境：現在的時間、時區、帳號、是否顯示帳號標記，以及待同步的標示。
/// </summary>
/// <param name="Now">現在的時間。</param>
/// <param name="Zone">時區。</param>
/// <param name="FirstDayOfWeek">一週的第一天。</param>
/// <param name="Account">所屬帳號；查不到時為 <see langword="null"/>。</param>
/// <param name="ShowsAccount">是否顯示帳號標記。</param>
/// <param name="PendingSyncVisible">現在是否顯示待同步的圖示（變更建立之後要經過一段時間才顯示）。</param>
/// <param name="PendingSyncText">待同步圖示的說明文字。</param>
internal sealed record ThreadRowContext(
    DateTimeOffset Now,
    TimeZoneInfo Zone,
    DayOfWeek FirstDayOfWeek,
    Account? Account,
    bool ShowsAccount,
    bool PendingSyncVisible = false,
    string PendingSyncText = "");

/// <summary>
/// 郵件列的投影：一個討論串在清單上要顯示的所有資訊。列的外觀完全由這些屬性決定，
/// 清單控制項回收容器時不需要保存任何狀態。
/// </summary>
public sealed class ThreadRowViewModel : ObservableObject
{
    private bool _isSelected;
    private bool _isLead;
    private string? _gist;
    private string? _gistAutomation;
    private string? _triageHint;

    internal ThreadRowViewModel(ThreadSummary summary, ThreadRowContext context)
    {
        Id = summary.Id;
        Update(summary, context);
    }

    public ThreadId Id { get; }

    public ThreadSummary Summary { get; private set; } = null!;

    /// <summary>寄件者摘要。</summary>
    public string Participants { get; private set; } = string.Empty;

    /// <summary>頭像代表的地址：第一位參與者；沒有參與者時為 <see langword="null"/>。</summary>
    public string? AvatarAddress { get; private set; }

    /// <summary>主旨；沒有主旨時是「（沒有主旨）」，並以 <see cref="HasSubject"/> 區分樣式。</summary>
    public string Subject { get; private set; } = string.Empty;

    public bool HasSubject => Summary.Subject.Length > 0;

    /// <summary>摘要；內文尚未下載時為 <see langword="null"/>，畫面不顯示摘要也不以其他文字代替。</summary>
    public string? Snippet => Summary.Snippet;

    public string TimeText { get; private set; } = string.Empty;

    /// <summary>完整的日期與時間，供工具提示使用。</summary>
    public string FullTimeText { get; private set; } = string.Empty;

    public int MessageCount => Summary.MessageCount;

    public bool ShowsMessageCount => Summary.MessageCount > 1;

    public bool IsUnread => Summary.IsUnread;

    public bool IsStarred => Summary.IsStarred;

    public bool HasAttachments => Summary.HasAttachments;

    public bool HasDraft => Summary.HasDraft;

    /// <summary>
    /// 顯示待同步的圖示。討論串有還沒送出的變更，而且變更已經建立一段時間；
    /// 變更本身在 <see cref="ThreadSummary.IsPendingSync"/>。
    /// </summary>
    public bool IsPendingSync { get; private set; }

    /// <summary>待同步圖示的說明文字。</summary>
    public string PendingSyncText { get; private set; } = string.Empty;

    public bool NeedsAttention => Summary.NeedsAttention;

    /// <summary>討論串稍後處理中（例如出現在搜尋結果或所有郵件中）；清單列以圖示標示。</summary>
    public bool IsSnoozed => Summary.SnoozedUntil is not null;

    /// <summary>稍後處理中的說明與喚回時間，供圖示的工具提示與輔助技術使用；不在稍後處理中時是空字串。</summary>
    public string SnoozedText { get; private set; } = string.Empty;

    /// <summary>
    /// 智慧整理的一句話重點（沒有重點時是結構化卡片的一行說明）；只來自本機已有的結果，清單不會因此執行任何 AI。沒有時為 <see langword="null"/>。
    /// </summary>
    public string? Gist => _gist;

    /// <summary>智慧整理的「可能需要處理」提示；沒有時為 <see langword="null"/>。</summary>
    public string? TriageHint => _triageHint;

    public string? AccountName { get; private set; }

    /// <summary>帳號的識別色索引，1 到 8；找不到帳號時為 0。</summary>
    public int AccountColor { get; private set; }

    /// <summary>檢視包含多個帳號時顯示帳號標記。</summary>
    public bool ShowsAccount { get; private set; }

    public DateGroup DateGroup { get; private set; }

    public string DateGroupTitle => DateGroup.Title;

    /// <summary>輔助技術讀出的完整名稱，只包含成立的項目。</summary>
    public string AutomationName { get; private set; } = string.Empty;

    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }

    public bool IsLead
    {
        get => _isLead;
        internal set => SetProperty(ref _isLead, value);
    }

    internal void Update(ThreadSummary summary, ThreadRowContext context)
    {
        Summary = summary;
        Participants = ThreadRowText.Participants(summary, ThreadRowText.OwnAddresses(context.Account));
        AvatarAddress = (summary.Senders.Count > 0 ? summary.Senders : summary.Recipients) is [{ Address: var address }, ..] ? address : null;
        Subject = summary.Subject.Length > 0 ? summary.Subject : MailboxStrings.Table["NoSubject"];
        TimeText = ThreadRowText.Time(summary.LastActivity, context.Now, context.Zone);
        FullTimeText = ThreadRowText.FullTime(summary.LastActivity, context.Zone);
        AccountName = context.Account?.Name;
        AccountColor = context.Account?.IdentityColor ?? 0;
        ShowsAccount = context.ShowsAccount && context.Account is not null;
        DateGroup = DateGroup.For(summary.LastActivity, context.Now, context.Zone, context.FirstDayOfWeek);
        IsPendingSync = context.PendingSyncVisible;
        PendingSyncText = context.PendingSyncText;
        SnoozedText = summary.SnoozedUntil is { } until
            ? SnoozeStrings.Table.Format("Row.Snoozed", ThreadRowText.FullTime(until, context.Zone))
            : string.Empty;
        AutomationName = BuildAutomationName();

        // 整列一起換內容：以空白的屬性名稱通知所有欄位，不逐一通知
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// 只換智慧整理的重點與提示（已在地化的文字）；列的其他內容不變。
    /// </summary>
    /// <param name="gist">顯示的重點；沒有時為 <see langword="null"/>。</param>
    /// <param name="gistAutomation">輔助名稱中讀出的重點（例如「AI 重點：…」）。</param>
    /// <param name="hint">「可能需要處理」的提示。</param>
    internal void SetTriage(string? gist, string? gistAutomation, string? hint)
    {
        if (_gist == gist && _gistAutomation == gistAutomation && _triageHint == hint)
        {
            return;
        }

        _gist = gist;
        _gistAutomation = gistAutomation;
        _triageHint = hint;
        AutomationName = BuildAutomationName();
        OnPropertyChanged(nameof(Gist));
        OnPropertyChanged(nameof(TriageHint));
        OnPropertyChanged(nameof(AutomationName));
    }

    /// <summary>
    /// 只換待同步的標示；變更建立一段時間之後才顯示圖示，那時列的其他內容沒有改變。
    /// </summary>
    internal void SetPendingSync(bool visible, string text)
    {
        if (IsPendingSync == visible && PendingSyncText == text)
        {
            return;
        }

        IsPendingSync = visible;
        PendingSyncText = text;
        AutomationName = BuildAutomationName();
        OnPropertyChanged(nameof(IsPendingSync));
        OnPropertyChanged(nameof(PendingSyncText));
        OnPropertyChanged(nameof(AutomationName));
    }

    private string BuildAutomationName()
    {
        var parts = new List<string>();
        if (IsUnread)
        {
            parts.Add(MailboxStrings.Table["AutomationUnread"]);
        }

        parts.Add(Participants);
        parts.Add(Subject);
        parts.Add(FullTimeText);
        if (ShowsMessageCount)
        {
            parts.Add(MailboxStrings.Table.Format("AutomationMessageCount", MessageCount));
        }

        if (HasDraft)
        {
            parts.Add(MailboxStrings.Table["AutomationDraft"]);
        }

        if (HasAttachments)
        {
            parts.Add(MailboxStrings.Table["AutomationAttachments"]);
        }

        if (IsStarred)
        {
            parts.Add(MailboxStrings.Table["AutomationStarred"]);
        }

        if (IsPendingSync)
        {
            parts.Add(string.IsNullOrWhiteSpace(PendingSyncText) ? MailboxStrings.Table["AutomationPendingSync"] : PendingSyncText);
        }

        if (NeedsAttention)
        {
            parts.Add(MailboxStrings.Table["AutomationNeedsAttention"]);
        }

        if (IsSnoozed)
        {
            parts.Add(SnoozedText);
        }

        if (_triageHint is { } hint)
        {
            parts.Add(hint);
        }

        if (_gistAutomation is { } gist)
        {
            parts.Add(gist);
        }

        if (ShowsAccount && AccountName is not null)
        {
            parts.Add(AccountName);
        }

        return string.Join(MailboxStrings.Table["AutomationSeparator"], parts);
    }
}
