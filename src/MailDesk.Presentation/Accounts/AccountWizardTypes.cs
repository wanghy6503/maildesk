using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Accounts;

/// <summary>精靈目前顯示的步驟。檢視依它切換內容；每個步驟的名稱見 <see cref="AccountWizardViewModel.StepTitle"/>。</summary>
public enum AccountWizardStep
{
    /// <summary>輸入電子郵件位址與顯示名稱，選擇郵件服務（預設依位址判斷）。</summary>
    Address,

    /// <summary>以 OAuth 登入的供應者還沒有匯入 OAuth 用戶端：建立與匯入的指引。</summary>
    OAuthClientImport,

    /// <summary>說明將開啟系統瀏覽器登入，等待使用者開始。</summary>
    OAuthSignIn,

    /// <summary>已開始登入，等待使用者在瀏覽器中完成；之後的登入檢查也在這個步驟中進行。</summary>
    OAuthWaiting,

    /// <summary>內建的密碼類供應者：說明應用程式專用密碼的取得方式並輸入密碼。</summary>
    AppPassword,

    /// <summary>沒有符合的供應者：手動設定收信與寄信伺服器並輸入密碼。</summary>
    ManualSettings,

    /// <summary>以密碼新增時，登入檢查進行中。</summary>
    Checking,

    /// <summary>登入檢查沒有通過：分別顯示收信與寄信伺服器的結果。</summary>
    CheckResult,
}

/// <summary>依位址或使用者的選擇決定的新增方式。</summary>
public enum AccountWizardFlow
{
    /// <summary>Google、Microsoft：在系統瀏覽器以 OAuth 登入。</summary>
    OAuth,

    /// <summary>內建的密碼類供應者（iCloud、Yahoo、Fastmail）：伺服器取自描述，只輸入密碼。</summary>
    ProviderPassword,

    /// <summary>其他網域：手動設定伺服器與密碼。</summary>
    Manual,
}

/// <summary>位址步驟中「郵件服務」的一個選項。</summary>
/// <param name="Label">顯示的名稱：品牌名稱，或「依位址判斷」。</param>
/// <param name="Provider">選擇的內建描述；<see langword="null"/> 表示依位址的網域判斷。</param>
/// <remarks><see cref="ToString"/> 是 <see cref="Label"/>：清單控制項與輔助技術直接以它呈現。</remarks>
public sealed record ProviderOption(string Label, MailProviderDescriptor? Provider)
{
    public override string ToString() => Label;
}

/// <summary>手動設定中「加密方式」的一個選項。</summary>
/// <param name="Label">在地化的名稱。</param>
/// <param name="Value">加密方式。</param>
/// <remarks><see cref="ToString"/> 是 <see cref="Label"/>：清單控制項與輔助技術直接以它呈現。</remarks>
public sealed record SecurityOption(string Label, ConnectionSecurity Value)
{
    public override string ToString() => Label;
}

/// <summary>帳號已加入（新增或重新連線）。精靈已經關閉或正在關閉。</summary>
/// <param name="account">新增或重新連線的帳號。</param>
/// <param name="outcome"><see cref="AccountSetupOutcome.Added"/> 或 <see cref="AccountSetupOutcome.Reconnected"/>。</param>
/// <param name="message">給使用者看的完成訊息（含位址），例如以短暫通知呈現。</param>
public sealed class AccountAddedEventArgs(AccountId account, AccountSetupOutcome outcome, string message) : EventArgs
{
    public AccountId Account { get; } = account;

    public AccountSetupOutcome Outcome { get; } = outcome;

    public string Message { get; } = message;
}

/// <summary>
/// 精靈需要的原生能力，由桌面程式實作：選擇並讀取用戶端設定檔、複製文字、以系統瀏覽器開啟說明網頁。
/// 所有方法都在介面執行緒上呼叫。
/// </summary>
public interface IAccountWizardPlatform
{
    /// <summary>
    /// 讓使用者選擇 Google 的 OAuth 用戶端設定檔並讀取它的文字內容。檔案留在原處，不複製、不保留路徑。
    /// </summary>
    /// <returns>檔案的內容；使用者取消選擇時為 <see langword="null"/>。</returns>
    /// <exception cref="IOException">檔案無法讀取（不存在、被鎖住、太大）。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有讀取檔案的權限。</exception>
    Task<string?> PickClientFileAsync(CancellationToken cancellationToken);

    /// <summary>把文字放到剪貼簿。</summary>
    /// <returns>是否成功；剪貼簿被其他程式占用時為 <see langword="false"/>。</returns>
    bool CopyText(string text);

    /// <summary>以系統預設的瀏覽器開啟 https 網頁。</summary>
    /// <returns>是否成功交給瀏覽器。</returns>
    bool OpenWebPage(Uri address);
}

/// <summary>
/// 密碼欄位，由檢視實作（例如 WPF 的 <c>PasswordBox</c>）。精靈不把密碼存在自己的屬性中：只在呼叫新增的當下讀取一次，
/// 以字串交給 <see cref="IAccountUseCases.AddPasswordAccountAsync"/>，不寫入日誌。
/// </summary>
public interface IPasswordInput
{
    /// <summary>目前輸入的密碼；沒有輸入時是空字串。</summary>
    string ReadPassword();
}
