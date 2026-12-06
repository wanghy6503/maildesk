using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Rules;

/// <summary>規則的穩定識別碼。</summary>
public readonly record struct RuleId(long Value);

/// <summary>一條規則的條件如何組合。</summary>
public enum RuleMatchMode
{
    /// <summary>每一個條件都符合。</summary>
    All,

    /// <summary>任何一個條件符合。</summary>
    Any,
}

/// <summary>條件比對的郵件欄位。</summary>
public enum RuleField
{
    /// <summary>寄件者（From）每個位址的名稱與位址。</summary>
    From,

    /// <summary>收件者：To、Cc 與 Bcc 每個位址的名稱與位址。</summary>
    Recipients,

    /// <summary>副本（Cc）每個位址的名稱與位址。</summary>
    Cc,

    /// <summary>回覆地址（Reply-To）每個位址的名稱與位址。</summary>
    ReplyTo,

    /// <summary>主旨。</summary>
    Subject,

    /// <summary>內文的純文字：內文部分解碼後的文字，HTML 去掉標記、指令碼與樣式，不是 HTML 原文。</summary>
    Body,

    /// <summary>每個附件的檔名。</summary>
    AttachmentName,

    /// <summary>郵件是否有附件；比較方式只能是 <see cref="RuleComparison.EqualTo"/>，值是 <c>true</c> 或 <c>false</c>。</summary>
    HasAttachment,
}

/// <summary>
/// 文字的比較方式。比較不分大小寫，郵件的文字與條件的值都先經 NFKC 正規化（全形英數字與半形相同）。
/// 欄位有多個值（位址欄位的每個名稱與位址、每個附件檔名）時任一個符合即符合；
/// 只有 <see cref="DoesNotContain"/> 要每一個值都不包含（沒有任何值時成立）。
/// </summary>
public enum RuleComparison
{
    Contains,
    DoesNotContain,
    BeginsWith,
    EndsWith,
    EqualTo,

    /// <summary>
    /// 符合正規表示式：以不回溯的引擎、不分大小寫執行，單次比對上限 100 毫秒。
    /// 樣式本身不經正規化（正規化可能改變它的語法，例如把全形括號變成群組），郵件的文字仍先經 NFKC 正規化。
    /// </summary>
    MatchesRegex,
}

/// <summary>一個條件：欄位、比較方式與值。</summary>
/// <param name="Field">比對的欄位。</param>
/// <param name="Comparison">比較方式；<see cref="RuleField.HasAttachment"/> 只能是 <see cref="RuleComparison.EqualTo"/>。</param>
/// <param name="Value">
/// 比較的值；不能是空字串。<see cref="RuleField.HasAttachment"/> 是 <c>true</c> 或 <c>false</c>；
/// <see cref="RuleComparison.MatchesRegex"/> 是正規表示式的樣式。
/// </param>
public sealed record RuleCondition(RuleField Field, RuleComparison Comparison, string Value)
{
    /// <summary><see cref="RuleField.HasAttachment"/> 為真時的值。</summary>
    public const string True = "true";

    /// <summary><see cref="RuleField.HasAttachment"/> 為假時的值。</summary>
    public const string False = "false";

    /// <summary>「有附件」或「沒有附件」的條件。</summary>
    public static RuleCondition HasAttachment(bool value) => new(RuleField.HasAttachment, RuleComparison.EqualTo, value ? True : False);
}

/// <summary>規則符合時對郵件所屬的討論串執行的動作。</summary>
public enum RuleActionKind
{
    MarkRead,
    Star,

    /// <summary>搬移到資料夾；只有使用資料夾的帳號，目的地是 <see cref="RuleAction.Folder"/>。</summary>
    MoveToFolder,

    /// <summary>加上標籤；只有使用標籤的帳號，標籤是 <see cref="RuleAction.Folder"/>。</summary>
    AddLabel,

    Archive,

    /// <summary>移到垃圾桶（不是永久刪除）。</summary>
    MoveToTrash,
}

/// <summary>一個動作。</summary>
/// <param name="Kind">動作。</param>
/// <param name="Folder">搬移的目的資料夾或加上的標籤；其他動作沒有。</param>
public sealed record RuleAction(RuleActionKind Kind, FolderId? Folder = null);

/// <summary>規則被自動停用的原因。</summary>
public enum RuleDisabledReason
{
    /// <summary>正規表示式的比對超過 100 毫秒。</summary>
    RegexTimeout,

    /// <summary>正規表示式無法建立（例如儲存之後引擎的支援改變）。</summary>
    RegexInvalid,

    /// <summary>目的資料夾或標籤不存在，或已不能作為目的地（例如成為寄件備份）。</summary>
    DestinationMissing,
}

/// <summary>規則可以由使用者設定的內容；新增與修改都以它表示。</summary>
public sealed record RuleDefinition
{
    /// <summary>名稱；不能是空白。通知與活動明細以它稱呼規則。</summary>
    public required string Name { get; init; }

    /// <summary>是否啟用；停用的規則不比對任何郵件。修改為啟用時清除自動停用的原因。</summary>
    public bool Enabled { get; init; } = true;

    public RuleMatchMode MatchMode { get; init; } = RuleMatchMode.All;

    /// <summary>條件，至少一個。</summary>
    public required IReadOnlyList<RuleCondition> Conditions { get; init; }

    /// <summary>動作，至少一個；依序執行。</summary>
    public required IReadOnlyList<RuleAction> Actions { get; init; }

    /// <summary>符合之後不再處理後面的規則。</summary>
    public bool StopProcessing { get; init; }
}

/// <summary>儲存的一條規則。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="Account">所屬的帳號；規則只比對這個帳號的郵件。</param>
/// <param name="Order">帳號內的順序，從 0 開始連續編號。</param>
/// <param name="Definition">內容。</param>
/// <param name="DisabledReason">自動停用的原因；使用者停用或沒有停用時為 <see langword="null"/>。</param>
/// <param name="CreatedAt">建立的時間。</param>
/// <param name="ModifiedAt">最後修改的時間（含自動停用）。</param>
public sealed record MailRule(
    RuleId Id,
    AccountId Account,
    int Order,
    RuleDefinition Definition,
    RuleDisabledReason? DisabledReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset ModifiedAt)
{
    public string Name => Definition.Name;

    public bool Enabled => Definition.Enabled;
}

/// <summary>一個帳號的規則清單與規則版本。</summary>
/// <param name="Account">帳號。</param>
/// <param name="Version">規則版本：任何規則的新增、修改、刪除、排序與自動停用都讓它加一。</param>
/// <param name="Rules">依順序排列的規則。</param>
public sealed record RuleSet(AccountId Account, long Version, IReadOnlyList<MailRule> Rules);
