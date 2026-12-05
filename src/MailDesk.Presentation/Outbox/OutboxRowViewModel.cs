using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Sending;

namespace MailDesk.Presentation.Outbox;

/// <summary>
/// 待寄匣清單的一列：收件者、主旨、帳號、狀態文字與時間。同一筆寄送的列在重新讀取之間沿用，
/// 選取與鍵盤焦點因此不會因為狀態改變而遺失。
/// </summary>
public sealed class OutboxRowViewModel : ObservableObject
{
    private OutboxEntry _entry;
    private OutboxGroup _group;
    private string _account = string.Empty;
    private string _status = string.Empty;
    private string _time = string.Empty;

    internal OutboxRowViewModel(OutboxEntry entry)
    {
        _entry = entry;
        _group = OutboxText.GroupOf(entry);
    }

    public SubmissionId Id => _entry.Id;

    /// <summary>最近一次讀到的寄送。</summary>
    public OutboxEntry Entry => _entry;

    public OutboxGroup Group => _group;

    /// <summary>所屬的組的名稱；清單以它分組。</summary>
    public string GroupTitle => OutboxText.GroupTitle(_group);

    /// <summary>需要處理的列（結果待確認、需要處理、寄件副本失敗）。</summary>
    public bool NeedsAttention => _group == OutboxGroup.Attention;

    /// <summary>收件者摘要。</summary>
    public string Recipients => OutboxText.Recipients(_entry);

    public string Subject => OutboxText.Subject(_entry);

    /// <summary>帳號的名稱。</summary>
    public string Account
    {
        get => _account;
        private set
        {
            if (SetProperty(ref _account, value))
            {
                OnPropertyChanged(nameof(AutomationName));
            }
        }
    }

    /// <summary>狀態文字，例如「5 秒後寄出」「無法寄出：伺服器拒絕了收件者」。</summary>
    public string Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(AutomationName));
            }
        }
    }

    /// <summary>時間：排程中是預定的時間。</summary>
    public string Time
    {
        get => _time;
        private set
        {
            if (SetProperty(ref _time, value))
            {
                OnPropertyChanged(nameof(AutomationName));
            }
        }
    }

    /// <summary>輔助技術讀出的名稱：收件者、主旨、帳號、狀態與時間。</summary>
    public string AutomationName => OutboxStrings.Format("Row.Name", Recipients, Subject, Account, Status, Time);

    /// <summary>清單容器為每個資料項目建立的輔助節點以這個字串為名稱。</summary>
    public override string ToString() => AutomationName;

    internal void Update(OutboxEntry entry, string account)
    {
        _entry = entry;
        _group = OutboxText.GroupOf(entry);
        Account = account;
        OnPropertyChanged(nameof(Entry));
        OnPropertyChanged(nameof(Group));
        OnPropertyChanged(nameof(GroupTitle));
        OnPropertyChanged(nameof(NeedsAttention));
        OnPropertyChanged(nameof(Recipients));
        OnPropertyChanged(nameof(Subject));
        OnPropertyChanged(nameof(AutomationName));
    }

    internal void SetTexts(string status, string time)
    {
        Status = status;
        Time = time;
    }
}
