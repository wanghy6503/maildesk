using System.Windows;
using System.Windows.Controls;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Accounts.Settings;

namespace MailDesk.Desktop.Accounts.Settings;

/// <summary>
/// 設定中心帳號頁的檢視；資料與流程都在 ViewModel。這裡只提供「重新登入」的密碼欄位：密碼留在 <see cref="PasswordBox"/> 中，
/// 只在登入的當下被讀取一次。詳細設定的範本在選取的帳號改變時沿用同一個欄位，所以以欄位的資料內容（那個帳號的重新登入）改變為準：
/// 改變時清空欄位、接到新的帳號；檢視卸載時也清空。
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

    /// <summary>密碼欄位的資料內容改變（建立時，以及選取的帳號改變時）：接到那個帳號的重新登入。</summary>
    private void OnPasswordContextChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        Attach((PasswordBox)sender, e.NewValue as AccountSignInViewModel);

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

        // 另一個帳號（或沒有帳號）不沿用這個帳號輸入到一半的密碼
        if (_password is not null && (!ReferenceEquals(_password, password) || !ReferenceEquals(_signIn, signIn)))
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
