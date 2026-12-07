using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Integration;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Integration;

/// <summary>
/// 設定中心「一般」分類的「預設郵件程式」頁面：顯示現況（未註冊、已註冊但不是預設、是預設，以及註冊是否開啟目前的設定檔），
/// 「設為預設郵件程式」寫入註冊後開啟系統的預設應用程式設定，由使用者在系統中選擇；「移除註冊」刪除所有註冊。
/// </summary>
/// <remarks>系統的選擇在 MailDesk 之外改變，頁面在載入、每次動作之後與「重新檢查」時重新讀取現況。只能在介面執行緒上使用。</remarks>
public sealed class DefaultMailProgramPage : ObservableObject, ISettingsCenterPage
{
    /// <summary>頁面識別碼。</summary>
    public const string PageId = "defaultMailProgram";

    /// <summary>可以搜尋的項目：現況與「設為預設郵件程式」。</summary>
    public const string StatusItemId = "status";

    /// <summary>可以搜尋的項目：「移除註冊」。</summary>
    public const string UnregisterItemId = "unregister";

    private static readonly StringTable Text = IntegrationStrings.Table;

    private readonly IDefaultMailProgram _program;
    private DefaultMailProgramStatus _status = new(DefaultMailProgramState.NotRegistered, IsCurrentProfile: false);
    private string? _message;

    public DefaultMailProgramPage(IDefaultMailProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        _program = program;
        RegisterCommand = new RelayCommand(Register);
        UnregisterCommand = new RelayCommand(Unregister, () => IsRegistered);
        RefreshCommand = new RelayCommand(Refresh);
    }

    /// <summary>登錄時的資料：分類「一般」、順序 200、標題與可以搜尋的項目。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.General,
        200,
        () => Text["PageTitle"],
        () =>
        [
            new SettingsSearchEntry(StatusItemId, Text["StatusItemTitle"], Text["StatusItemDescription"], Keywords("StatusItemKeywords")),
            new SettingsSearchEntry(UnregisterItemId, Text["UnregisterItemTitle"], Text["UnregisterItemDescription"], Keywords("UnregisterItemKeywords")),
        ]);

    public string Id => PageId;


    /// <summary>目前讀到的現況。</summary>
    public DefaultMailProgramStatus Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(ProfileNote));
                OnPropertyChanged(nameof(IsRegistered));
                UnregisterCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>現況的說明。</summary>
    public string StatusText => Text["Status." + Status.State];

    /// <summary>註冊開啟的是另一個設定檔時的說明；沒有註冊或就是目前的設定檔時為 <see langword="null"/>。</summary>
    public string? ProfileNote => Status.State != DefaultMailProgramState.NotRegistered && !Status.IsCurrentProfile ? Text["OtherProfile"] : null;

    /// <summary>有註冊可以移除。</summary>
    public bool IsRegistered => Status.State != DefaultMailProgramState.NotRegistered;

    /// <summary>上一個動作的結果；沒有時為 <see langword="null"/>。</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>寫入註冊（指向目前的設定檔），接著開啟系統的預設應用程式設定。</summary>
    public IRelayCommand RegisterCommand { get; }

    /// <summary>刪除所有註冊。</summary>
    public IRelayCommand UnregisterCommand { get; }

    /// <summary>重新讀取現況（例如使用者在系統設定中選擇之後）。</summary>
    public IRelayCommand RefreshCommand { get; }

    public Task LoadAsync()
    {
        Refresh();
        return Task.CompletedTask;
    }

    public Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    public void Dispose()
    {
    }

    private void Register()
    {
        if (!_program.Register())
        {
            Message = Text["RegisterFailed"];
        }
        else
        {
            Message = _program.OpenSystemSettings() ? Text["ChooseInSystemSettings"] : Text["SystemSettingsFailed"];
        }

        Refresh();
    }

    private void Unregister()
    {
        Message = Text[_program.Unregister() ? "Unregistered" : "UnregisterFailed"];
        Refresh();
    }

    private void Refresh() => Status = _program.GetStatus();

    private static string[] Keywords(string key) =>
        Text[key].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
