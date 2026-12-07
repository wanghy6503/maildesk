using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Accounts.Settings;

/// <summary>深連結到帳號頁時，帳號的詳細設定要展開哪一部分。</summary>
public enum AccountSettingsFocus
{
    /// <summary>只選取帳號，不展開任何部分。</summary>
    Details,

    /// <summary>展開「重新登入」（重新輸入密碼或重新完成 OAuth 登入）。</summary>
    SignIn,

    /// <summary>展開伺服器出示的不受信任的憑證與「信任這個憑證」。</summary>
    Certificate,

    /// <summary>展開帳號狀態的說明與建議的處理方式。</summary>
    Help,
}

/// <summary>
/// 開啟設定中心的帳號頁並選取一個帳號：記下要選取的帳號與要展開的部分，再以 <see cref="ISettingsCenterLauncher"/>
/// 開啟帳號頁、捲動到那個帳號在清單中的項目（<see cref="AccountsSettingsPage.ItemFor"/>）。頁面建立或已開啟時取走這個要求。
/// 整個程序一個；只能在介面執行緒上使用。
/// </summary>
public sealed class AccountSettingsLink
{
    private readonly Func<ISettingsCenterLauncher?> _launcher;
    private readonly Action _unavailable;
    private (AccountId Account, AccountSettingsFocus Focus)? _pending;

    /// <param name="launcher">按下時才取得設定中心（容器中可能還沒有）；為 <see langword="null"/> 時呼叫 <paramref name="unavailable"/>。</param>
    /// <param name="unavailable">沒有設定中心時告知使用者（例如以主視窗的短暫通知）。</param>
    public AccountSettingsLink(Func<ISettingsCenterLauncher?> launcher, Action unavailable)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(unavailable);
        _launcher = launcher;
        _unavailable = unavailable;
    }

    /// <summary>有新的要求時引發（已開啟的帳號頁據此選取帳號）；在呼叫 <see cref="Show"/> 的執行緒上。</summary>
    public event EventHandler? Requested;

    /// <summary>開啟帳號頁並選取 <paramref name="account"/>，展開 <paramref name="focus"/> 指定的部分。</summary>
    public void Show(AccountId account, AccountSettingsFocus focus = AccountSettingsFocus.Details)
    {
        _pending = (account, focus);
        Requested?.Invoke(this, EventArgs.Empty);
        if (_launcher() is { } launcher)
        {
            launcher.Open(AccountsSettingsPage.PageId, AccountsSettingsPage.ItemFor(account));
        }
        else
        {
            _pending = null;
            _unavailable();
        }
    }

    /// <summary>取走尚未處理的要求；沒有時為 <see langword="null"/>。</summary>
    internal (AccountId Account, AccountSettingsFocus Focus)? Take()
    {
        (AccountId, AccountSettingsFocus)? pending = _pending;
        _pending = null;
        return pending;
    }
}

/// <summary>
/// 帳號頁要求主視窗或其他視窗做的事，由桌面程式實作。精靈、資料夾用途與寄件身分都在自己的視窗或主視窗的覆蓋層中，
/// 主視窗隱藏時先顯示它。只能在介面執行緒上呼叫。
/// </summary>
public interface IAccountSettingsNavigation
{
    /// <summary>在主視窗開啟帳號新增精靈（主視窗隱藏或最小化時先顯示）。</summary>
    void AddAccount();

    /// <summary>
    /// 在主視窗開啟精靈的設定步驟並帶入帳號現有的設定（密碼帳號是手動設定，OAuth 帳號是登入），完成時取代這個帳號的設定。
    /// 帳號不存在或是本機封存時不做任何事。
    /// </summary>
    Task ReconfigureAsync(AccountId account);

    /// <summary>開啟寄件身分的管理視窗並選取這個帳號。</summary>
    void OpenIdentities(AccountId account);

    /// <summary>在主視窗為帳號的一個資料夾開啟「指定用途」的覆蓋層；資料夾不能指定用途時以主視窗的短暫通知說明原因。</summary>
    void AssignFolderRole(AccountId account, FolderId folder);

    /// <summary>開啟 AI 管理視窗的「智慧整理」分頁（啟用前要確認資料外傳的地方）。</summary>
    void OpenSmartTriageSettings();
}

/// <summary>
/// 帳號狀態的動作中屬於帳號頁的四個（重新設定、重新登入、檢視憑證、說明）：資料夾窗格的狀態圖示與需要處理中心經由
/// <see cref="Status.AccountCommands"/> 呼叫它。重新設定直接開啟精靈；其餘深連結到帳號頁的帳號並展開對應的部分。
/// </summary>
public sealed class AccountStatusActions
{
    private readonly IAccountSettingsNavigation _navigation;
    private readonly AccountSettingsLink _link;
    private readonly Action<Exception>? _onFailure;

    public AccountStatusActions(IAccountSettingsNavigation navigation, AccountSettingsLink link, Action<Exception>? onFailure = null)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentNullException.ThrowIfNull(link);
        _navigation = navigation;
        _link = link;
        _onFailure = onFailure;
    }

    /// <summary>最近一次重新設定的工作；供呼叫端等待。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    /// <summary>這裡處理的動作。</summary>
    public static bool Handles(AccountAction action) =>
        action is AccountAction.Reconfigure or AccountAction.SignInAgain or AccountAction.ViewCertificate or AccountAction.ShowHelp;

    /// <summary>執行一個動作。</summary>
    /// <exception cref="ArgumentOutOfRangeException">不是這裡處理的動作（<see cref="Handles"/> 為假）。</exception>
    public void Run(AccountId account, AccountAction action)
    {
        switch (action)
        {
            case AccountAction.Reconfigure:
                CurrentWork = ObserveAsync(_navigation.ReconfigureAsync(account));
                break;
            case AccountAction.SignInAgain:
                _link.Show(account, AccountSettingsFocus.SignIn);
                break;
            case AccountAction.ViewCertificate:
                _link.Show(account, AccountSettingsFocus.Certificate);
                break;
            case AccountAction.ShowHelp:
                _link.Show(account, AccountSettingsFocus.Help);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, "The account action is not handled by the accounts page.");
        }
    }

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work;
        }
#pragma warning disable CA1031 // 命令不得因為背景工作失敗而讓應用程式結束；失敗交給呼叫端記錄
        catch (Exception exception) when (_onFailure is not null)
#pragma warning restore CA1031
        {
            _onFailure(exception);
        }
    }
}

/// <summary>帳號頁的項目識別碼。</summary>
internal static class AccountItemIds
{
    private const string AccountPrefix = "account-";

    public static string For(AccountId account) => AccountPrefix + account.Value.ToString(CultureInfo.InvariantCulture);
}
