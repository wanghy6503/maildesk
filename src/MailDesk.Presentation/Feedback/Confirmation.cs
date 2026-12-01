namespace MailDesk.Presentation.Feedback;

/// <summary>
/// 要求使用者確認一個有實際後果、無法復原的決定。
/// </summary>
/// <param name="Title">標題。</param>
/// <param name="Message">內容：會發生什麼事。</param>
/// <param name="PrimaryText">主要動作的文字，以動詞說明結果，例如「刪除 3 個討論串」。</param>
public sealed record ConfirmationRequest(string Title, string Message, string PrimaryText)
{
    /// <summary>主要動作是否為破壞性的操作；是的話預設按鈕改為取消。</summary>
    public bool IsDestructive { get; init; }

    /// <summary>取消的文字；沒有指定時使用「取消」。</summary>
    public string? CancelText { get; init; }

    /// <summary>可選的第三個動作，例如「不儲存就關閉」。</summary>
    public string? SecondaryText { get; init; }

    /// <summary>可選的「不再詢問」核取項目的文字；沒有指定時不顯示核取項目。</summary>
    public string? DontAskAgainText { get; init; }
}

/// <summary>使用者的選擇。Esc 與關閉對話框都是 <see cref="Cancel"/>。</summary>
public enum ConfirmationChoice
{
    Primary,
    Secondary,
    Cancel,
}

/// <summary>交給介面層顯示的對話框：預設文字與預設按鈕都已經決定。</summary>
public sealed record ConfirmationDialog(
    string Title,
    string Message,
    string PrimaryText,
    bool IsDestructive,
    string CancelText,
    string? SecondaryText,
    string? DontAskAgainText,
    ConfirmationChoice DefaultChoice);

/// <param name="Choice">使用者的選擇。</param>
/// <param name="DontAskAgain">使用者確認時是否勾選了「不再詢問」；取消時一律是 <see langword="false"/>。</param>
public sealed record ConfirmationResult(ConfirmationChoice Choice, bool DontAskAgain)
{
    public static ConfirmationResult Cancelled { get; } = new(ConfirmationChoice.Cancel, false);
}

/// <summary>
/// 把對話框顯示出來並等待使用者選擇，由介面層實作。一次只會被要求顯示一個對話框。
/// Esc、關閉對話框或視窗關閉時回傳取消（或以取消的工作結束）。
/// </summary>
public interface IConfirmationPresenter
{
    Task<ConfirmationResult> ShowAsync(ConfirmationDialog dialog);
}
