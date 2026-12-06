namespace MailDesk.Core.Ai;

/// <summary>這次要送出的內容種類；同意的畫面據此說明會把什麼送到服務。</summary>
[Flags]
public enum AiOutboundContent
{
    None = 0,

    /// <summary>郵件的標頭（寄件者、收件者、日期、主旨、附件檔名）與內文。</summary>
    MessageText = 1,

    /// <summary>使用者在郵件中選取的文字。</summary>
    Selection = 2,

    /// <summary>使用者自己的草稿。</summary>
    Draft = 4,

    /// <summary>使用者輸入的指示、問題或描述。</summary>
    UserText = 8,

    /// <summary>信箱工具回傳的郵件資料（「詢問信箱」）。</summary>
    MailboxData = 16,

    /// <summary>已產生的重點（每日簡報）。</summary>
    Highlights = 32,
}

/// <summary>詢問使用者是否允許把內容送到遠端供應者。</summary>
/// <param name="Provider">供應者。</param>
/// <param name="ProviderName">供應者的名稱。</param>
/// <param name="Host">端點的主機。</param>
/// <param name="ModelId">模型識別碼。</param>
/// <param name="ModelDisplayName">模型設定檔的顯示名稱。</param>
/// <param name="Action">動作。</param>
/// <param name="Content">這次要送出的內容種類。</param>
/// <param name="EachSend">供應者設了「每次送出前確認」；為否時是第一次（或來源、金鑰改變之後）的同意，允許後會被記住。</param>
public sealed record AiConsentRequest(
    AiProviderId Provider,
    string ProviderName,
    string Host,
    string ModelId,
    string ModelDisplayName,
    AiAction Action,
    AiOutboundContent Content,
    bool EachSend);

/// <summary>使用者的選擇。預設值是取消。</summary>
public enum AiConsentDecision
{
    /// <summary>取消：任務以「資料政策尚未同意」失敗，不送出任何請求。</summary>
    Cancel,

    /// <summary>允許：送出；不是「每次確認」時記住這個同意。</summary>
    Allow,
}

/// <summary>
/// 外傳同意的詢問，由介面實作（顯示端點的主機、模型、內容種類與「郵件內容會送到這個服務」）。
/// 閘道一次只詢問一個，並在詢問之前再次檢查是否已經同意，所以同時開始的任務不會重複詢問。
/// </summary>
public interface IAiConsentPrompt
{
    /// <summary>詢問使用者。可以在任何執行緒上呼叫；實作要自行切換到介面執行緒。</summary>
    /// <param name="request">要說明的內容。</param>
    /// <param name="cancellationToken">任務被取消時取消；實作應關閉詢問並以 <see cref="OperationCanceledException"/> 結束。</param>
    Task<AiConsentDecision> RequestAsync(AiConsentRequest request, CancellationToken cancellationToken);
}

/// <summary>沒有介面時使用的詢問：一律取消，所以沒有介面就不會有任何外傳。</summary>
public sealed class DenyingAiConsentPrompt : IAiConsentPrompt
{
    public static DenyingAiConsentPrompt Instance { get; } = new();

    public Task<AiConsentDecision> RequestAsync(AiConsentRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(AiConsentDecision.Cancel);
}
