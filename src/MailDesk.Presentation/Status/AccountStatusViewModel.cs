using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;

namespace MailDesk.Presentation.Status;

/// <summary>
/// 一個帳號的同步狀態在介面上的樣子：資料夾窗格的狀態圖示、按下它顯示的說明，以及可以執行的動作。
/// </summary>
/// <remarks>只在介面執行緒上使用；狀態由 <see cref="SyncStatusViewModel"/> 在介面執行緒上更新。</remarks>
public sealed class AccountStatusViewModel : ObservableObject
{
    private readonly SyncStatusViewModel _owner;
    private AccountStatusView? _status;

    internal AccountStatusViewModel(SyncStatusViewModel owner, AccountId account)
    {
        _owner = owner;
        Account = account;
    }

    public AccountId Account { get; }

    /// <summary>同步服務還沒有發布這個帳號的狀態時為 <see langword="null"/>。</summary>
    public AccountStatusView? Status => _status;

    public AccountSyncState? State => _status?.State;

    /// <summary>狀態圖示的種類；還沒有狀態時不顯示圖示。</summary>
    public AccountStatusIcon Icon => _status is null ? AccountStatusIcon.None : AccountStatusText.Icon(_status.State);

    /// <summary>有狀態圖示可以按。</summary>
    public bool HasIcon => Icon != AccountStatusIcon.None;

    /// <summary>狀態的說明；還沒有狀態時是空字串。</summary>
    public string Message => _status is null ? string.Empty : AccountStatusText.Message(_status);

    /// <summary>可以執行的動作，依建議的順序。</summary>
    public IReadOnlyList<AccountActionItem> Actions { get; private set; } = [];

    /// <summary>執行一個動作；不在 <see cref="Actions"/> 中的動作也會執行，呼叫端自行限制。</summary>
    public void Execute(AccountAction action) => _owner.Execute(Account, action);

    internal void Update(AccountStatusView? status)
    {
        _status = status;
        Actions = status is null ? [] : [.. status.Actions.Select(AccountStatusText.Item)];

        // 狀態一次換掉所有欄位：以空白的屬性名稱通知全部，不逐一通知
        OnPropertyChanged(string.Empty);
    }
}
