using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Status;

namespace MailDesk.Presentation.Accounts.Settings;

/// <summary>帳號清單中的一列：名稱、位址、識別色、狀態，以及上移與下移。</summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class AccountRowViewModel : ObservableObject
{
    private readonly AccountStatusViewModel? _status;
    private AccountProfile _profile;
    private bool _canMoveUp;
    private bool _canMoveDown;

    internal AccountRowViewModel(AccountProfile profile, AccountStatusViewModel? status, Func<AccountRowViewModel, int, Task> move)
    {
        _profile = profile;
        _status = status;
        MoveUpCommand = new AsyncRelayCommand(() => move(this, -1), () => _canMoveUp);
        MoveDownCommand = new AsyncRelayCommand(() => move(this, 1), () => _canMoveDown);
    }

    public AccountId Id => _profile.Id;

    internal AccountProfile Profile => _profile;

    /// <summary>設定中心以它捲動到這一列（深連結）。</summary>
    public string ItemId => AccountsSettingsPage.ItemFor(Id);

    /// <summary>顯示名稱，沒有時是位址。</summary>
    public string Name => DisplayNameOf(_profile);

    /// <summary>位址；本機封存是「只在這台電腦上」。</summary>
    public string Address => _profile.IsLocalArchive ? AccountsSettingsStrings.Get("LocalArchive.Address") : _profile.Address;

    public int IdentityColor => _profile.IdentityColor;

    public bool IsLocalArchive => _profile.IsLocalArchive;

    /// <summary>帳號狀態的說明。</summary>
    public string StatusText => StatusOf(_profile, _status);

    /// <summary>輔助技術讀出的名稱：名稱、位址與狀態。</summary>
    public string AutomationName => AccountsSettingsStrings.Format("Row.Name", Name, Address, StatusText);

    /// <summary>「上移」按鈕讀出的名稱。</summary>
    public string MoveUpName => AccountsSettingsStrings.Format("Row.MoveUp", Name);

    /// <summary>「下移」按鈕讀出的名稱。</summary>
    public string MoveDownName => AccountsSettingsStrings.Format("Row.MoveDown", Name);

    /// <summary>上移一個位置（排列順序立即保存，資料夾窗格跟著改變）。</summary>
    public IAsyncRelayCommand MoveUpCommand { get; }

    /// <summary>下移一個位置。</summary>
    public IAsyncRelayCommand MoveDownCommand { get; }

    /// <summary>顯示名稱，沒有時是位址（本機封存一定有名稱）。</summary>
    internal static string DisplayNameOf(AccountProfile profile) =>
        string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.Address : profile.DisplayName;

    /// <summary>
    /// 清單與詳細設定上的狀態：本機封存、已停用，或同步狀態的說明（還沒有狀態時是「等待連線」）。
    /// </summary>
    internal static string StatusOf(AccountProfile profile, AccountStatusViewModel? status) =>
        profile.IsLocalArchive ? AccountsSettingsStrings.Get("Status.LocalArchive")
        : status is { Message.Length: > 0 } ? status.Message
        : !profile.Enabled ? AccountsSettingsStrings.Get("Status.Disabled")
        : AccountsSettingsStrings.Get("Status.Pending");

    internal void Update(AccountProfile profile)
    {
        _profile = profile;
        OnPropertyChanged(string.Empty);
    }

    internal void RefreshStatus()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(AutomationName));
    }

    internal void SetPosition(bool canMoveUp, bool canMoveDown)
    {
        _canMoveUp = canMoveUp;
        _canMoveDown = canMoveDown;
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
    }
}
