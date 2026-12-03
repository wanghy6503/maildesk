using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Accounts;

namespace MailDesk.Presentation.Accounts;

/// <summary>一個伺服器的檢查狀態。</summary>
public enum ServerCheckStatus
{
    NotChecked,
    Checking,
    Succeeded,
    Failed,
}

/// <summary>不受信任的伺服器憑證，整理成給使用者檢視的文字。</summary>
/// <param name="Subject">主體。</param>
/// <param name="Issuer">簽發者。</param>
/// <param name="Validity">有效期間，以使用者所在時區的日期表示。</param>
/// <param name="Fingerprint">SHA-256 指紋，兩個大寫十六進位字元一組、以冒號分隔。</param>
/// <param name="Problems">作業系統驗證時發現的問題；沒有時是空字串。</param>
/// <param name="Sha256">放行時使用的原始指紋：64 個小寫十六進位字元。</param>
public sealed record CertificateDetails(string Subject, string Issuer, string Validity, string Fingerprint, string Problems, string Sha256);

/// <summary>
/// 檢查結果中的一個伺服器：狀態、失敗的原因與建議，以及憑證不受信任時的憑證資訊與「信任這個憑證」。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class ServerCheckViewModel : ObservableObject
{
    private readonly TimeZoneInfo _zone;
    private ServerCheckStatus _status;
    private string? _reason;
    private string? _advice;
    private CertificateDetails? _certificate;

    internal ServerCheckViewModel(MailService service, string title, TimeZoneInfo zone, Func<ServerCheckViewModel, Task> trust, Func<bool> canTrust)
    {
        Service = service;
        Title = title;
        _zone = zone;
        TrustCertificateCommand = new AsyncRelayCommand(() => trust(this), () => _certificate is not null && canTrust());
    }

    public MailService Service { get; }

    /// <summary>「收信伺服器（IMAP）」或「寄信伺服器（SMTP）」。</summary>
    public string Title { get; }

    public ServerCheckStatus Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(AutomationName));
            }
        }
    }

    /// <summary>狀態的文字：尚未檢查、檢查中、可以登入、無法登入。</summary>
    public string StatusText => AccountWizardText.Get("ServerStatus_" + _status);

    /// <summary>輔助技術讀出的名稱：伺服器與狀態。</summary>
    public string AutomationName => AccountWizardText.Format("ServerStatusAutomation", Title, StatusText);

    /// <summary>失敗時發生了什麼；其他狀態為 <see langword="null"/>。</summary>
    public string? ReasonText
    {
        get => _reason;
        private set => SetProperty(ref _reason, value);
    }

    /// <summary>失敗時使用者可以怎麼做；其他狀態為 <see langword="null"/>。</summary>
    public string? AdviceText
    {
        get => _advice;
        private set => SetProperty(ref _advice, value);
    }

    /// <summary>伺服器出示不受信任的憑證時的憑證資訊；其他情形為 <see langword="null"/>。</summary>
    public CertificateDetails? Certificate
    {
        get => _certificate;
        private set
        {
            if (SetProperty(ref _certificate, value))
            {
                TrustCertificateCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>信任 <see cref="Certificate"/>：以它的指紋重新新增，伺服器出示的確實是這個憑證時才會被保存。</summary>
    public IAsyncRelayCommand TrustCertificateCommand { get; }

    internal void Reset() => Set(ServerCheckStatus.NotChecked, null, null, null);

    internal void SetChecking() => Set(ServerCheckStatus.Checking, null, null, null);

    internal void Apply(ServerSignInCheck check)
    {
        if (check.Error is not { } error)
        {
            Set(ServerCheckStatus.Succeeded, null, null, null);
            return;
        }

        CertificateDetails? certificate = check.UntrustedCertificate is { } info
            ? new CertificateDetails(
                info.Subject,
                info.Issuer,
                AccountWizardText.Validity(info.NotBefore, info.NotAfter, _zone),
                AccountWizardText.Fingerprint(info.Sha256),
                AccountWizardText.CertificateProblems(info.Problems),
                info.Sha256)
            : null;
        Set(ServerCheckStatus.Failed, AccountWizardText.ErrorReason(error.Reason), AccountWizardText.ErrorAdvice(error.Reason), certificate);
    }

    private void Set(ServerCheckStatus status, string? reason, string? advice, CertificateDetails? certificate)
    {
        Status = status;
        ReasonText = reason;
        AdviceText = advice;
        Certificate = certificate;
    }
}
