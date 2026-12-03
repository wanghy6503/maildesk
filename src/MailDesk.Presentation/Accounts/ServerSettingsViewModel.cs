using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;

namespace MailDesk.Presentation.Accounts;

/// <summary>
/// 手動設定中一個伺服器（收信或寄信）的欄位：主機、連接埠、加密方式與使用者名稱。
/// 連接埠改成已知的值時依慣例帶入加密方式；不加密只能由使用者明確選擇，選擇後 <see cref="IsUnencrypted"/> 讓檢視顯示警示。
/// </summary>
/// <remarks>只能在介面執行緒上使用。欄位的錯誤文字只在欄位有內容而不合法、或使用者嘗試送出之後才出現。</remarks>
public sealed class ServerSettingsViewModel : ObservableObject
{
    private string _host = string.Empty;
    private string _portText = string.Empty;
    private ConnectionSecurity _security = ConnectionSecurity.SslOnConnect;
    private string _userName = string.Empty;
    private bool _showErrors;

    internal ServerSettingsViewModel(string title)
    {
        Title = title;
        SecurityOptions = [.. Enum.GetValues<ConnectionSecurity>().Select(value => new SecurityOption(AccountWizardText.Security(value), value))];
    }

    /// <summary>主機、連接埠或加密方式被使用者改變；先前放行的憑證因此不再適用。</summary>
    internal event EventHandler? EndpointChanged;

    /// <summary>「收信伺服器（IMAP）」或「寄信伺服器（SMTP）」。</summary>
    public string Title { get; }

    /// <summary>加密方式的選項：連線即加密、STARTTLS、不加密。</summary>
    public IReadOnlyList<SecurityOption> SecurityOptions { get; }

    public string Host
    {
        get => _host;
        set
        {
            if (SetProperty(ref _host, value ?? string.Empty))
            {
                OnFieldChanged(endpoint: true);
            }
        }
    }

    /// <summary>連接埠的文字；改成 993、465（連線即加密）或 143、587、25（STARTTLS）時帶入對應的加密方式。</summary>
    public string PortText
    {
        get => _portText;
        set
        {
            if (!SetProperty(ref _portText, value ?? string.Empty))
            {
                return;
            }

            if (TryGetPort(out int port) && ProviderAutofill.SuggestSecurity(port) is { } suggested)
            {
                SetSecurity(suggested);
            }

            OnFieldChanged(endpoint: true);
        }
    }

    public ConnectionSecurity Security
    {
        get => _security;
        set
        {
            if (SetSecurity(value))
            {
                OnFieldChanged(endpoint: true);
            }
        }
    }

    /// <summary>目前選取的加密方式選項；供清單類的控制項繫結。清單控制項重建時可能暫時設為空，這時保持原本的選擇。</summary>
    public SecurityOption? SelectedSecurityOption
    {
        get => SecurityOptions.First(option => option.Value == _security);
        set
        {
            if (value is not null)
            {
                Security = value.Value;
            }
        }
    }

    public string UserName
    {
        get => _userName;
        set
        {
            if (SetProperty(ref _userName, value ?? string.Empty))
            {
                OnFieldChanged(endpoint: false);
            }
        }
    }

    /// <summary>選擇了不加密：檢視顯示密碼與郵件會以明文傳送的警示。</summary>
    public bool IsUnencrypted => _security == ConnectionSecurity.None;

    public string? HostError => (_showErrors || _host.Length > 0) && string.IsNullOrWhiteSpace(_host) ? AccountWizardText.Get("HostRequired") : null;

    public string? PortError => (_showErrors || _portText.Length > 0) && !TryGetPort(out _) ? AccountWizardText.Get("PortInvalid") : null;

    public string? UserNameError => (_showErrors || _userName.Length > 0) && string.IsNullOrWhiteSpace(_userName) ? AccountWizardText.Get("UserNameRequired") : null;

    /// <summary>所有欄位都可以組成伺服器設定。</summary>
    public bool IsValid => !string.IsNullOrWhiteSpace(_host) && TryGetPort(out _) && !string.IsNullOrWhiteSpace(_userName);

    /// <summary>以建議值重新填入所有欄位，不視為使用者的修改。</summary>
    internal void Load(ServerSuggestion suggestion)
    {
        _host = suggestion.Host;
        _portText = suggestion.Port.ToString(CultureInfo.InvariantCulture);
        _security = suggestion.Security;
        _userName = suggestion.UserName;
        _showErrors = false;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>使用者嘗試送出：之後空白的欄位也顯示錯誤。</summary>
    internal void ShowErrors()
    {
        _showErrors = true;
        RaiseErrorsChanged();
    }

    /// <summary>把欄位套到建議值上；只在 <see cref="IsValid"/> 時呼叫。</summary>
    internal ServerSuggestion ApplyTo(ServerSuggestion suggestion)
    {
        if (!TryGetPort(out int port) || !IsValid)
        {
            throw new InvalidOperationException("The server fields are not valid.");
        }

        return suggestion with { Host = _host.Trim(), Port = port, Security = _security, UserName = _userName.Trim() };
    }

    private bool TryGetPort(out int port) =>
        int.TryParse(_portText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;

    private bool SetSecurity(ConnectionSecurity value)
    {
        if (!SetProperty(ref _security, value, nameof(Security)))
        {
            return false;
        }

        OnPropertyChanged(nameof(SelectedSecurityOption));
        OnPropertyChanged(nameof(IsUnencrypted));
        return true;
    }

    private void OnFieldChanged(bool endpoint)
    {
        RaiseErrorsChanged();
        if (endpoint)
        {
            EndpointChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RaiseErrorsChanged()
    {
        OnPropertyChanged(nameof(HostError));
        OnPropertyChanged(nameof(PortError));
        OnPropertyChanged(nameof(UserNameError));
        OnPropertyChanged(nameof(IsValid));
    }
}
