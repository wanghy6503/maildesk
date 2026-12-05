namespace MailDesk.Core.Compose;

/// <summary>寄件身分在送出前檢查時的狀態，由呼叫端依身分與它的帳號判斷。</summary>
public enum SendIdentityStatus
{
    /// <summary>身分存在，帳號啟用中而且不是範例資料。</summary>
    Available,

    /// <summary>草稿還沒有選擇寄件者。</summary>
    NotSelected,

    /// <summary>身分不存在，或它的帳號已停用、已移除、是範例資料。</summary>
    Unavailable,
}

/// <summary>草稿附件的狀態。</summary>
public enum DraftAttachmentState
{
    /// <summary>正在複製到內容檔案區。</summary>
    Adding,

    /// <summary>已就緒。</summary>
    Ready,

    /// <summary>失敗（讀取錯誤、超過大小、來源郵件無法下載）；要移除才能寄送。</summary>
    Failed,
}

/// <summary>送出前檢查所需的一個附件的事實。</summary>
/// <param name="Id">附件的識別碼（呼叫端的鍵，檢查結果以它指出有問題的附件）。</param>
/// <param name="FileName">檔名。</param>
/// <param name="State">狀態。</param>
/// <param name="Size">位元組數（加入中與失敗時可能是 0）。</param>
/// <param name="IsInline">是內嵌圖片（有 Content-ID、由文件參照）。</param>
public sealed record SendCheckAttachment(long Id, string FileName, DraftAttachmentState State, long Size, bool IsInline);

/// <summary>送出前檢查的輸入：草稿保存之後的事實。</summary>
/// <param name="Identity">寄件身分的狀態。</param>
/// <param name="Addresses">收件者、副本與密件副本。</param>
/// <param name="Subject">主旨。</param>
/// <param name="Attachments">所有附件與內嵌圖片。</param>
/// <param name="UserText">使用者撰寫的純文字（不含簽名、引文與轉寄標頭），由編輯器提供。</param>
/// <param name="UnfilledVariables">文件中空白的範本變數數。</param>
public sealed record SendCheckFacts(
    SendIdentityStatus Identity,
    DraftAddresses Addresses,
    string Subject,
    IReadOnlyList<SendCheckAttachment> Attachments,
    string UserText,
    int UnfilledVariables);

/// <summary>阻擋寄送的問題種類，依檢查的順序排列。</summary>
public enum SendBlockerKind
{
    /// <summary>沒有選擇寄件者。</summary>
    NoIdentity,

    /// <summary>身分不存在，或它的帳號已停用、已移除、是範例資料。</summary>
    IdentityUnavailable,

    /// <summary>收件者、副本、密件副本都是空的。</summary>
    NoRecipients,

    /// <summary>位址的格式不合法（<see cref="SendBlocker.Address"/> 是該位址）。</summary>
    InvalidAddress,

    /// <summary>位址的本機部分有非 ASCII 字元，不支援寄出（<see cref="SendBlocker.Address"/> 是該位址）。</summary>
    NonAsciiAddress,

    /// <summary>有失敗的附件（<see cref="SendBlocker.Attachment"/> 是該附件）。</summary>
    FailedAttachment,

    /// <summary>附件與內嵌圖片的總和超過上限。</summary>
    AttachmentsTooLarge,
}

/// <summary>一個阻擋寄送的問題。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Address">相關的位址；與位址無關時為 <see langword="null"/>。</param>
/// <param name="Attachment">相關的附件；與附件無關時為 <see langword="null"/>。</param>
public sealed record SendBlocker(SendBlockerKind Kind, string? Address = null, SendCheckAttachment? Attachment = null);

/// <summary>寄送前提醒使用者的問題種類。</summary>
public enum SendWarningKind
{
    /// <summary>主旨是空的。</summary>
    EmptySubject,

    /// <summary>使用者撰寫的內容提到附件，而草稿沒有任何不是內嵌圖片的附件。</summary>
    MissingAttachment,

    /// <summary>文件中仍有空白的範本變數（<see cref="SendWarning.Count"/> 是數目）。</summary>
    UnfilledVariables,
}

/// <summary>一個寄送前的警告。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Count">空白範本變數的數目；其他種類是 0。</param>
public sealed record SendWarning(SendWarningKind Kind, int Count = 0);

/// <summary>送出前檢查的結果。</summary>
/// <param name="Blockers">阻擋寄送的問題，依檢查的順序；介面顯示第一個並把焦點移到相關的欄位。</param>
/// <param name="Warnings">警告；沒有阻擋時介面列出全部，讓使用者選擇仍要寄送或取消。</param>
public sealed record SendCheckResult(IReadOnlyList<SendBlocker> Blockers, IReadOnlyList<SendWarning> Warnings)
{
    /// <summary>沒有阻擋寄送的問題。</summary>
    public bool CanSend => Blockers.Count == 0;
}

/// <summary>寄送前的阻擋與警告的判斷。附件仍在加入時的等待由呼叫端另外處理，不在這裡判斷。</summary>
public static class SendCheck
{
    /// <summary>一份草稿所有附件與內嵌圖片的總和上限（位元組）。</summary>
    public const long MaxTotalAttachmentBytes = 25_000_000;

    // 依序是 附件、附檔、附上、檔案如附 與英文的關鍵字；中文以跳脫序列表示，因為產品程式碼的字串常值不放中日韓文字。
    // attach 已涵蓋 attached 與 attachment，仍列出以對應完整的關鍵字清單
    private static readonly string[] AttachmentKeywords =
    [
        "\u9644\u4EF6",
        "\u9644\u6A94",
        "\u9644\u4E0A",
        "\u6A94\u6848\u5982\u9644",
        "attach",
        "attached",
        "attachment",
        "enclosed",
    ];

    /// <summary>依序檢查草稿，傳回所有阻擋與警告。</summary>
    public static SendCheckResult Evaluate(SendCheckFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        List<SendBlocker> blockers = [];
        if (facts.Identity == SendIdentityStatus.NotSelected)
        {
            blockers.Add(new SendBlocker(SendBlockerKind.NoIdentity));
        }
        else if (facts.Identity == SendIdentityStatus.Unavailable)
        {
            blockers.Add(new SendBlocker(SendBlockerKind.IdentityUnavailable));
        }

        List<string> addresses = [.. facts.Addresses.All.Select(address => address.Address)];
        if (addresses.Count == 0)
        {
            blockers.Add(new SendBlocker(SendBlockerKind.NoRecipients));
        }

        // 不合法的位址先全部列出，再列出本機部分不是 ASCII 的；不合法的位址不重複列為非 ASCII
        blockers.AddRange(addresses.Where(address => !AddressValidation.IsValid(address))
            .Select(address => new SendBlocker(SendBlockerKind.InvalidAddress, address)));
        blockers.AddRange(addresses.Where(address => AddressValidation.IsValid(address) && !AddressValidation.HasAsciiLocalPart(address))
            .Select(address => new SendBlocker(SendBlockerKind.NonAsciiAddress, address)));

        blockers.AddRange(facts.Attachments.Where(attachment => attachment.State == DraftAttachmentState.Failed)
            .Select(attachment => new SendBlocker(SendBlockerKind.FailedAttachment, Attachment: attachment)));
        if (facts.Attachments.Sum(attachment => attachment.Size) > MaxTotalAttachmentBytes)
        {
            blockers.Add(new SendBlocker(SendBlockerKind.AttachmentsTooLarge));
        }

        List<SendWarning> warnings = [];
        if (string.IsNullOrWhiteSpace(facts.Subject))
        {
            warnings.Add(new SendWarning(SendWarningKind.EmptySubject));
        }

        if (MentionsAttachment(facts.UserText) && !facts.Attachments.Any(attachment => !attachment.IsInline))
        {
            warnings.Add(new SendWarning(SendWarningKind.MissingAttachment));
        }

        if (facts.UnfilledVariables > 0)
        {
            warnings.Add(new SendWarning(SendWarningKind.UnfilledVariables, facts.UnfilledVariables));
        }

        return new SendCheckResult(blockers, warnings);
    }

    /// <summary>文字中出現提到附件的關鍵字（不分大小寫）。</summary>
    public static bool MentionsAttachment(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return AttachmentKeywords.Any(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase));
    }
}
