using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Status;

/// <summary>
/// 帳號狀態的動作所對應的命令。啟用帳號在這裡完成；重新設定開啟精靈並帶入帳號現有的設定，重新登入、檢視憑證與說明
/// 深連結到設定中心的帳號頁（<see cref="AccountStatusActions"/>）。沒有帳號頁的服務時（例如以範例資料啟動）說明還不能在這裡完成。
/// </summary>
/// <remarks>作用的帳號是 <see cref="SyncStatusViewModel.ActionAccount"/>，由按下動作的那個帳號節點設定。</remarks>
public sealed class AccountCommands
{
    private readonly SyncStatusViewModel _status;
    private readonly IAccountUseCases? _accounts;
    private readonly ToastService _toasts;
    private readonly Action<Exception>? _onFailure;
    private readonly Func<AccountStatusActions?> _actions;

    /// <param name="status">帳號狀態；動作作用的帳號取自它。</param>
    /// <param name="accounts">帳號的用例；沒有帳號與同步的模式中為 <see langword="null"/>。</param>
    /// <param name="toasts">浮動訊息，用來說明還不能在這裡完成的動作。</param>
    /// <param name="onFailure">啟用帳號失敗時的處理；省略時忽略失敗。</param>
    /// <param name="actions">
    /// 按下時才取得帳號頁的動作（容器中可能沒有）；省略或傳回 <see langword="null"/> 時重新設定、重新登入、檢視憑證與說明都說明還不能在這裡完成。
    /// </param>
    public AccountCommands(
        SyncStatusViewModel status,
        IAccountUseCases? accounts,
        ToastService toasts,
        Action<Exception>? onFailure = null,
        Func<AccountStatusActions?>? actions = null)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(toasts);
        _status = status;
        _accounts = accounts;
        _toasts = toasts;
        _onFailure = onFailure;
        _actions = actions ?? (() => null);
    }

    /// <summary>綁定帳號動作的命令。</summary>
    public void Bind(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.AccountEnable, _ => Enable());
        registry.Bind(CommandIds.AccountReconfigure, _ => Run(AccountAction.Reconfigure));
        registry.Bind(CommandIds.AccountSignInAgain, _ => Run(AccountAction.SignInAgain));
        registry.Bind(CommandIds.AccountViewCertificate, _ => Run(AccountAction.ViewCertificate));
        registry.Bind(CommandIds.AccountShowHelp, _ => Run(AccountAction.ShowHelp));
    }

    private void Run(AccountAction action)
    {
        if (_accounts is null || _status.ActionAccount is not { } account || _actions() is not { } actions)
        {
            NotHere();
            return;
        }

        actions.Run(account, action);
    }

    private void Enable()
    {
        if (_accounts is null || _status.ActionAccount is not { } account)
        {
            NotHere();
            return;
        }

        _ = EnableAsync(account);
    }

    private async Task EnableAsync(AccountId account)
    {
        try
        {
            await _accounts!.SetEnabledAsync(account, enabled: true);
        }
        catch (Exception exception) when (_onFailure is not null)
        {
            _onFailure(exception);
        }
    }

    private void NotHere() => _toasts.Show(new Toast(StatusStrings.Table["AccountActionNotHere"]));
}
