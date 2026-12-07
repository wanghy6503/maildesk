using System.Windows;
using System.Windows.Controls;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Accounts.Settings;

namespace MailDesk.Desktop.Accounts.Settings;

/// <summary>
/// 設定中心帳號頁的檢視；資料與流程都在 ViewModel。這裡只提供「重新登入」的密碼欄位：密碼留在 <see cref="PasswordBox"/> 中，
/// 只在登入的當下被讀取一次；選取的帳號改變或檢視卸載時清空欄位。
/// </summary>
internal sealed partial class AccountsSettingsPageView : UserControl, IPasswordInput
{
    private PasswordBox? _password;
    private AccountSignInViewModel? _signIn;

    public AccountsSettingsPageView()
    {
        InitializeComponent();
        Unloaded += (_, _) => Attach(null, null);
    }

    public string ReadPassword() => _password?.Password ?? string.Empty;

    /// <summary>密碼欄位建立時（選取的帳號改變時重新建立）：接到那個帳號的重新登入。</summary>
    private void OnPasswordLoaded(object sender, RoutedEventArgs e)
    {
        var password = (PasswordBox)sender;
        Attach(password, password.DataContext as AccountSignInViewModel);
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, _password) && _signIn is not null)
        {
            _signIn.HasPassword = HasPasswordText();
        }
    }

    private void Attach(PasswordBox? password, AccountSignInViewModel? signIn)
    {
        if (_signIn is not null && ReferenceEquals(_signIn.PasswordInput, this))
        {
            _signIn.PasswordInput = null;
        }

        if (_password is not null && !ReferenceEquals(_password, password))
        {
            _password.Clear();
        }

        _password = password;
        _signIn = signIn;
        if (signIn is not null)
        {
            signIn.PasswordInput = this;
            signIn.HasPassword = HasPasswordText();
        }
    }

    /// <summary>密碼欄位是否有內容；只看長度，不把密碼轉成字串。</summary>
    private bool HasPasswordText()
    {
        if (_password is null)
        {
            return false;
        }

        using System.Security.SecureString password = _password.SecurePassword;
        return password.Length > 0;
    }
}
