namespace MailDesk.Presentation.Attention;

/// <summary>需要處理中心的排序群組：數字小的群組排在前面，群組內依發生時間由新到舊。</summary>
public enum AttentionPriority
{
    /// <summary>可能遺失資料或重複寄送：寄送結果待確認、還原後暫停（含還原前未寄出的郵件）。</summary>
    DataAtRisk = 0,

    /// <summary>帳號無法同步：需要重新登入、憑證需要確認、需要重新設定、連線錯誤持續太久。</summary>
    AccountCannotSync = 1,

    /// <summary>其他需要處理的項目。</summary>
    Normal = 2,
}

/// <summary>項目的嚴重程度，決定中心每一列的圖示與顏色。</summary>
public enum AttentionSeverity
{
    /// <summary>值得注意，但不影響資料或收發（例如健康檢查的警告）。</summary>
    Warning,

    /// <summary>有東西沒有完成或無法運作，需要使用者動手。</summary>
    Error,
}

/// <summary>項目的主要動作：深連結到能處理它的位置。</summary>
/// <param name="Label">按鈕上的文字（已在地化）。</param>
/// <param name="Invoke">
/// 執行動作；在介面執行緒上呼叫。中心先關閉自己再呼叫它，所以動作可以把焦點移到別的地方。
/// 動作可能是非同步的：傳回的工作失敗時交給中心的失敗回報，不會成為未觀察的例外。
/// </param>
public sealed record AttentionAction(string Label, Func<Task> Invoke)
{
    /// <summary>以同步的動作建立。</summary>
    public static AttentionAction Of(string label, Action invoke)
    {
        ArgumentNullException.ThrowIfNull(invoke);
        return new AttentionAction(label, () =>
        {
            invoke();
            return Task.CompletedTask;
        });
    }
}

/// <summary>
/// 需要處理中心的一個項目。<see cref="Kind"/> 加上 <see cref="Entity"/> 就是去重的鍵（<see cref="Key"/>）：
/// 同一個實體的同一種問題只有一個項目，來源重新登記或重新啟動都不會重複。
/// </summary>
/// <param name="Kind">問題的種類，英文、不含冒號，例如 <c>submission</c>、<c>account.offline</c>。</param>
/// <param name="Entity">實體的識別（英文與數字，例如寄送或帳號的識別碼）；沒有特定實體的問題使用固定的值。</param>
/// <param name="Title">標題（已在地化），例如郵件的主旨或帳號的名稱。</param>
/// <param name="Description">一句說明（已在地化）：發生了什麼、為什麼需要處理。</param>
/// <param name="OccurredAt">發生的時間；排序與顯示都以它為準。</param>
/// <param name="Severity">嚴重程度。</param>
/// <param name="Priority">排序群組。</param>
/// <param name="PrimaryAction">主要的動作。</param>
public sealed record AttentionItem(
    string Kind,
    string Entity,
    string Title,
    string Description,
    DateTimeOffset OccurredAt,
    AttentionSeverity Severity,
    AttentionPriority Priority,
    AttentionAction PrimaryAction)
{
    /// <summary>去重的鍵：<c>種類:實體</c>。</summary>
    public string Key { get; internal init; } = KeyOf(Kind, Entity);

    /// <summary>
    /// 可以略過時，代表「目前這個問題」的狀態（例如錯誤的原因或健康檢查發現的情況），只用代碼與數字，不含路徑、位址或內容
    /// （它會保存在設定檔）。略過之後，同一個鍵以相同的狀態再登記時仍然隱藏；狀態不同、或問題解決之後再發生時再出現。
    /// 不能略過的項目為 <see langword="null"/>。
    /// </summary>
    public string? DismissState { get; init; }

    /// <summary>可以略過。</summary>
    public bool CanDismiss => DismissState is not null;

    /// <summary>以種類與實體組成去重的鍵。</summary>
    public static string KeyOf(string kind, string entity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);
        return kind + ":" + entity;
    }
}
